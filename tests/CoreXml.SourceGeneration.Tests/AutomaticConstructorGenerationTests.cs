using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class AutomaticConstructorGenerationTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = CoreXml.TestSupport.RoslynTestReferences.Full;
    private static (Compilation Output, GeneratorDriverRunResult Run) Generate(string source, IEnumerable<MetadataReference>? references = null)
    {
        var parse = new CSharpParseOptions(LanguageVersion.Latest);
        var input = CSharpCompilation.Create("AutomaticCtorProbe", [CSharpSyntaxTree.ParseText(source, parse)], references ?? References,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable, allowUnsafe: true));
        GeneratorDriver driver = CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()], parseOptions: parse);
        driver = driver.RunGeneratorsAndUpdateCompilation(input, out var output, out _); return (output, driver.GetRunResult());
    }
    private static byte[] Emit(Compilation output) { using var pe = new MemoryStream(); var result = output.Emit(pe); result.Success.ShouldBeTrue(string.Join("\n", result.Diagnostics)); result.Diagnostics.Any(d => d.Severity >= DiagnosticSeverity.Warning).ShouldBeFalse(); return pe.ToArray(); }

    [Test]
    public void Default_and_Metadata_emit_real_closed_constructor_calls_and_execute_independent_alias_record_and_transport_checks()
    {
        const string code = """
            using System; using System.IO; using System.Text; using CoreXml; using CoreXml.Serialization;
            public static class Probe { public static int Created,After; }
            [XmlRoot("wire")] public class Model : IXmlOnDeserialized {
                public Model(string? label,int count){Label=label;Count=count;Probe.Created++;}
                [XmlElement("alias",Namespace="urn:x"),XmlPropertyOrder(-7)] public string? Label{get;}
                [XmlAttribute("n"),XmlRequired,XmlPropertyOrder(9)] public int Count{get;}
                public void OnDeserialized(){if(Count!=7||Label!="hi")throw new Exception("fields before hooks");Probe.After++;}
            }
            public sealed record Record([property:XmlAttribute("n")]int Count,[property:XmlElement("name")]string? Name);
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(Record))]public partial class C:XmlSerializerContext{}
            [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)]
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(Record))]public partial class D:XmlSerializerContext{}
            public static class Consumer {
                static void Row(Model? m){if(m?.Count!=7||m.Label!="hi")throw new Exception("value");}
                public static string Run(){
                    const string xml="<wire n='7'><q:alias xmlns:q='urn:x'>hi</q:alias></wire>";
                    foreach(XmlSerializerContext c in new XmlSerializerContext[]{new C(),new D()}){
                        var info=c.GetTypeInfo(typeof(Model))!;if(info.CreateObject!=null||info.CreateObjectWithArgs==null||Probe.Created!=Probe.After)throw new Exception("metadata activation");
                        Row(XmlSerializer.Deserialize<Model>(xml,c));Row((Model?)XmlSerializer.Deserialize(xml,typeof(Model),c));
                        Row(XmlSerializer.Deserialize<Model>(xml.AsSpan(),c));Row(XmlSerializer.Deserialize<Model>(Encoding.UTF8.GetBytes(xml).AsSpan(),c));
                        using var s=new MemoryStream(Encoding.UTF8.GetBytes(xml));Row(XmlSerializer.Deserialize<Model>(s,c));if(!s.CanRead)throw new Exception("borrowed");
                        Row((Model?)XmlSerializer.Deserialize(xml,new XmlSerializerOptions(),info));
                        var r=XmlSerializer.Deserialize<Record>("<Record n='3'><name>x</name></Record>",c)!;if(r.Count!=3||r.Name!="x")throw new Exception("record");
                        try{XmlSerializer.Deserialize<Model>("<wire/>",c);throw new Exception("required");}catch(CoreXml.XmlProcessingException){}
                    }
                    if(Probe.Created!=12||Probe.After!=12)throw new Exception("one constructor/hook per read");return "ok";
                }
            }
            """;
        var (output, run) = Generate(code); run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldAllMatch(s => { string text = s.SourceText.ToString(); text.ShouldContain("static __args => new global::Model",Shouldly.Case.Sensitive); text.ShouldContain("__members[",Shouldly.Case.Sensitive); text.ShouldNotContain("new global::Model()",Shouldly.Case.Sensitive); });
        var load = new AssemblyLoadContext("automatic-ctor", true);
        try
        {
            var assembly = load.LoadFromStream(new MemoryStream(Emit(output))); var model = assembly.GetType("Model", true)!;
            var edges = assembly.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)).SelectMany(Edges).ToArray();
            edges.Count(e => e.Op == OpCodes.Newobj && e.Target is ConstructorInfo c && c.DeclaringType == model && c.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[] { typeof(string), typeof(int) })).ShouldBe(2);
            assembly.GetType("Consumer", true)!.GetMethod("Run")!.Invoke(null, null).ShouldBe("ok");
        }
        finally { load.Unload(); }
    }

    [Test]
    public void Unsupported_constructor_shapes_and_nested_dependencies_fail_STXG002_without_losing_a_healthy_context()
    {
        var cases = new[] {
            "public class Model{public Model(int unused){} public int Value{get;}}",
            "public class Model{public Model([System.Runtime.InteropServices.Optional]int value){} public int Value{get;}}",
            "public class Model{public Model(params byte[] value){} public byte[] Value{get;}=new byte[0];}",
            "public class Model{public Model(int value){}public Model(string value){}public int Value{get;}}",
            "public class Model{public Model(int value){}public string Value{get;}=\"\";}",
            "public class Model{public Model(int VALUE,int value){}public int Value{get;}public int value{get;}}",
            "public class Model{public Model(int value){}public int Value{get;}public int Computed=>Value;}",
            "public class Model{public Model(int value){}public required int Value{get;init;}}",
            "public class Model{[System.Obsolete(\"no\",true)]public Model(int value){}public int Value{get;}}",
            "public class Model{private Model(){}public int Value{get;}}",
            "public class Model{public int Value{get;private init;}}"
        };
        foreach (var model in cases)
        {
            var (output, run) = Generate("using CoreXml.Serialization;" + model + "[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}");
            run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); var source = run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem(); source.SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive); source.SourceText.ToString().ShouldNotContain("partial class Broken",Shouldly.Case.Sensitive);
        }
        // Generic base, non-scalar collection ctor arg, and nested parameterized children/items are now supported (#1355).
        var supportedCases = new[] {
            "public class Base<T>{}public class Model:Base<int>{public Model(int value){Value=value;}public int Value{get;}}",
            "public class Model{public Model(System.Collections.Generic.List<int> value){Value=value;}public System.Collections.Generic.List<int> Value{get;}}",
            "public class Child{public Child(int value){Value=value;}public int Value{get;}}public class Model{public Child? Child{get;set;}}",
            "public class Child{public Child(int value){Value=value;}public int Value{get;}}public class Model{public System.Collections.Generic.List<Child> Children{get;set;}=new();}"
        };
        foreach (var model in supportedCases)
        {
            var (output, run) = Generate("using CoreXml.Serialization;" + model + "[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");
            run.Diagnostics.ShouldBeEmpty(); Emit(output);
        }
    }

    [Test]
    public void New_constructor_profile_requires_the_exact_C0_metadata_signature_and_globally_bound_Core()
    {
        const string model = "using CoreXml.Serialization;public class Model{public Model(int value){Value=value;}public int Value{get;}}[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}";
        var core = References.Single(r => string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal));
        var refs = References.Where(r => r != core).ToArray();
        const string oldCore = """
            using System;using System.Collections.Generic;
            namespace CoreXml{public static class XmlSerializer{}public class XmlSerializerOptions{}public enum XmlUnmappedMemberHandling{Skip,Disallow}}
            namespace CoreXml.Serialization{
                public sealed class XmlSerializableAttribute:Attribute{public XmlSerializableAttribute(Type t){}}
                public sealed class XmlSourceGenerationOptionsAttribute:Attribute{}
                public abstract class XmlSerializerContext{public global::CoreXml.XmlSerializerOptions Options{get;}=new();public abstract Metadata.XmlTypeInfo? GetTypeInfo(Type t);}
            }
            namespace CoreXml.Serialization.Metadata{
                public class XmlPropertyInfo{}
                public class XmlTypeInfo{}
                public sealed class XmlTypeInfo<T>:XmlTypeInfo{public XmlTypeInfo(string root,Func<T>? creator,IEnumerable<XmlPropertyInfo> members,string ns="") {}}
            }
            """;
        var fake = CSharpCompilation.Create("OldCore", [CSharpSyntaxTree.ParseText(oldCore)], refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        using var pe = new MemoryStream(Emit(fake)); var oldReference = MetadataReference.CreateFromImage(pe.ToArray());
        var (_, run) = Generate(model, refs.Append(oldReference)); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Diagnostics.ShouldNotBeEmpty(); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
        var alias = core.WithProperties(core.Properties.WithAliases(["xml"]));
        var (_, hidden) = Generate("extern alias xml;using xml::CoreXml.Serialization;public class Model{public Model(int value){Value=value;}public int Value{get;}}[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}", refs.Append(alias));
        hidden.Diagnostics.ShouldNotBeEmpty(); hidden.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); hidden.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }

    [Test]
    public void Thirty_two_slots_compile_and_execute_but_thirty_three_do_not_emit_and_legacy_source_stays_on_its_old_path()
    {
        foreach (int count in new[] { 32, 33 })
        {
            string names = string.Join(",", Enumerable.Range(0, count).Select(i => "int p" + i));
            string members = string.Concat(Enumerable.Range(0, count).Select(i => "public int P" + i + "{get;}=p" + i + ";"));
            string code = "using CoreXml.Serialization;public class Model(" + names + "){" + members + "}[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}";
            var (output, run) = Generate(code);
            if (count == 33) { run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty(); continue; }
            run.Diagnostics.ShouldBeEmpty(); var load = new AssemblyLoadContext("arity32", true);
            try { var assembly = load.LoadFromStream(new MemoryStream(Emit(output))); var model = assembly.GetType("Model", true)!; var context = (XmlSerializerContext)Activator.CreateInstance(assembly.GetType("C", true)!)!; var value = XmlSerializer.Deserialize("<Model/>", model, context)!; model.GetProperty("P31")!.GetValue(value).ShouldBe(0); context.GetTypeInfo(model)!.ConstructorParameters.Count.ShouldBe(32); }
            finally { load.Unload(); }
        }
        var (_, legacy) = Generate("using CoreXml.Serialization;public class Model{public int Value{get;set;}}[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");
        legacy.Diagnostics.ShouldBeEmpty(); string text = legacy.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString(); text.ShouldContain("static () => new global::Model()",Shouldly.Case.Sensitive); text.ShouldNotContain("__members",Shouldly.Case.Sensitive); text.ShouldNotContain("__args",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Optional_defaults_emit_bit_exact_values_and_execute_for_source_and_imported_models()
    {
        const string models = """
            using System;using System.Runtime.CompilerServices;using System.Runtime.InteropServices;
            public enum E:short{None,Ready=9}
            public sealed record Model(int Count=7,string? Label="a&<\r\n",E? Mode=E.Ready,int? Maybe=17,decimal Money=-0.00m,double Number=-0.0d,float Single=float.NaN,Memory<byte> Buffer=default,Int128 Wide=default);
            public sealed record Clock([Optional,DateTimeConstant(638000000000000000)]DateTime Value);
            public sealed record Literals(char Character='&',bool Flag=true,uint Unsigned=uint.MaxValue,long Signed=long.MinValue,ulong Big=ulong.MaxValue,double Infinity=double.PositiveInfinity);
            """;
        const string consumer = """
            using CoreXml;using CoreXml.Serialization;
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(Clock))][XmlSerializable(typeof(Literals))]public partial class C:XmlSerializerContext{}
            [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)]
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(Clock))][XmlSerializable(typeof(Literals))]public partial class D:XmlSerializerContext{}
            public static class Consumer{public static string Run(){
                foreach(XmlSerializerContext c in new XmlSerializerContext[]{new C(),new D()}){
                    var m=XmlSerializer.Deserialize<Model>("<Model/>",c)!;
                    if(m.Count!=7||m.Label!="a&<\r\n"||m.Mode!=E.Ready||m.Maybe!=17||!m.Buffer.IsEmpty||m.Wide!=0)throw new System.Exception("typed");
                    var bits=decimal.GetBits(m.Money);if(bits[0]!=0||bits[1]!=0||bits[2]!=0||bits[3]!=unchecked((int)0x80020000))throw new System.Exception("decimal bits");
                    if(System.BitConverter.DoubleToInt64Bits(m.Number)!=long.MinValue||!float.IsNaN(m.Single))throw new System.Exception("float bits");
                    if(XmlSerializer.Deserialize<Clock>("<Clock/>",c)!.Value.Ticks!=638000000000000000)throw new System.Exception("clock");
                    var v=XmlSerializer.Deserialize<Literals>("<Literals/>",c)!;if(v.Character!='&'||!v.Flag||v.Unsigned!=uint.MaxValue||v.Signed!=long.MinValue||v.Big!=ulong.MaxValue||!double.IsPositiveInfinity(v.Infinity))throw new System.Exception("literal bounds");
                    var present=XmlSerializer.Deserialize<Model>("<Model><Count>0</Count><Label/><Mode xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>",c)!;
                    if(present.Count!=0||present.Label!=""||present.Mode!=null)throw new System.Exception("presence");
                }return "ok";
            }}
            """;
        var component = CSharpCompilation.Create("OptionalModels", [CSharpSyntaxTree.ParseText(models)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable));
        byte[] modelImage = Emit(component);
        foreach (bool imported in new[] { false, true })
        {
            var refs = imported ? References.Append(MetadataReference.CreateFromImage(modelImage)) : References;
            // Consumer using directives must precede source declarations.
            var (output, run) = Generate(imported ? consumer : consumer[..consumer.IndexOf("[XmlSerializable", StringComparison.Ordinal)] + models + consumer[consumer.IndexOf("[XmlSerializable", StringComparison.Ordinal)..], refs);
            run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
            run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldAllMatch(s => { string text=s.SourceText.ToString(); text.ShouldContain("Int64BitsToDouble",Shouldly.Case.Sensitive); text.ShouldContain("new decimal(",Shouldly.Case.Sensitive); text.ShouldContain("new global::System.DateTime(",Shouldly.Case.Sensitive); });
            var load = new AssemblyLoadContext("optional" + imported, true);
            try
            {
                if (imported) load.LoadFromStream(new MemoryStream(modelImage));
                var assembly=load.LoadFromStream(new MemoryStream(Emit(output))); assembly.GetType("Consumer",true)!.GetMethod("Run")!.Invoke(null,null).ShouldBe("ok");
                if (!imported)
                {
                    var model=assembly.GetType("Model",true)!;var edges=assembly.GetTypes().SelectMany(t=>t.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly)).SelectMany(Edges);
                    edges.Count(e=>e.Op==OpCodes.Newobj&&e.Target is ConstructorInfo c&&c.DeclaringType==model&&c.GetParameters().Length==9).ShouldBe(4);
                }
            }
            finally { load.Unload(); }
        }
    }

    [Test]
    public void Optional_float_defaults_reject_a_rebound_global_BitConverter_without_losing_a_healthy_context()
    {
        const string code="using CoreXml.Serialization;namespace System{public static class BitConverter{public static double Int64BitsToDouble(long value)=>throw new global::System.Exception();}}public class Model(double value=-0.0d){public double Value{get;}=value;}[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}";
        var (_,run)=Generate(code);run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));var text=run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();text.ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);text.ShouldNotContain("partial class Broken",Shouldly.Case.Sensitive);
    }

    [Test]
    public void Optional_defaults_keep_thirty_two_slot_limit_and_do_not_expand_nested_plans()
    {
        foreach(int count in new[]{32,33})
        {
            string parameters=string.Join(",",Enumerable.Range(0,count).Select(i=>"int p"+i+"="+(i+1)));
            string members=string.Concat(Enumerable.Range(0,count).Select(i=>"public int P"+i+"{get;}=p"+i+";"));
            var(output,run)=Generate("using CoreXml.Serialization;public class Model("+parameters+"){"+members+"}[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");
            if(count==33){run.Diagnostics.ShouldNotBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();continue;}run.Diagnostics.ShouldBeEmpty();
            var load=new AssemblyLoadContext("optional32",true);try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));var c=(XmlSerializerContext)Activator.CreateInstance(a.GetType("C",true)!)!;var t=a.GetType("Model",true)!;var value=XmlSerializer.Deserialize("<Model/>",t,c)!;t.GetProperty("P31")!.GetValue(value).ShouldBe(32);}finally{load.Unload();}
        }
        var(nestedOut,nested)=Generate("using CoreXml.Serialization;public class Child(int value=7){public int Value{get;}=value;}public class Model{public Child? Value{get;set;}}[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");nested.Diagnostics.ShouldBeEmpty();Emit(nestedOut);
    }

    [Test]
    public void Marker_selection_executes_chosen_constructor_for_source_and_imported_models_in_both_modes()
    {
        const string models = """
            using System;using Pick=CoreXml.Serialization.XmlConstructorAttribute;
            public sealed class Model{
                [Obsolete("unselected",true)]public Model()=>throw new Exception("zero");public Model(string other)=>throw new Exception("other");
                [Pick]public Model(int value=7){Value=value;}public int Value{get;}
            }
            [method:Pick]public sealed record Record(int Value=7,string? Label="fallback"){public Record():this(-1,"zero"){}}
            public sealed class Zero{[Pick]public Zero(){UsedZero=true;}public Zero(int value)=>throw new Exception("other");public int Value{get;set;}[global::CoreXml.Serialization.XmlIgnore]public bool UsedZero{get;}}
            """;
        const string consumer = """
            using CoreXml;using CoreXml.Serialization;
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(Record))][XmlSerializable(typeof(Zero))]public partial class C:XmlSerializerContext{}
            [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)]
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(Record))][XmlSerializable(typeof(Zero))]public partial class D:XmlSerializerContext{}
            public static class Consumer{public static string Run(){foreach(XmlSerializerContext c in new XmlSerializerContext[]{new C(),new D()}){
                var m=XmlSerializer.Deserialize<Model>("<Model/>",c)!;if(m.Value!=7)throw new System.Exception("default");
                if(XmlSerializer.Deserialize<Model>("<Model><Value>3</Value></Model>",c)!.Value!=3)throw new System.Exception("value");
                var r=XmlSerializer.Deserialize<Record>("<Record/>",c)!;if(r.Value!=7||r.Label!="fallback")throw new System.Exception("record");
                var z=XmlSerializer.Deserialize<Zero>("<Zero><Value>9</Value></Zero>",c)!;if(z.Value!=9||!z.UsedZero)throw new System.Exception("zero");
            }return "ok";}}
            """;
        var modelCompilation=CSharpCompilation.Create("MarkedModels",[CSharpSyntaxTree.ParseText(models)],References,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,nullableContextOptions:NullableContextOptions.Enable));var image=Emit(modelCompilation);
        foreach(bool imported in new[]{false,true})
        {
            var refs=imported?References.Append(MetadataReference.CreateFromImage(image)):References;
            int at=consumer.IndexOf("[XmlSerializable",StringComparison.Ordinal);var(output,run)=Generate(imported?consumer:consumer[..at]+models+consumer[at..],refs);run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
            run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldAllMatch(s=>{s.SourceText.ToString().ShouldContain("static __args => new global::Model",Shouldly.Case.Sensitive);s.SourceText.ToString().ShouldNotContain("new global::Model()",Shouldly.Case.Sensitive);});
            var load=new AssemblyLoadContext("marked"+imported,true);try{if(imported)load.LoadFromStream(new MemoryStream(image));var a=load.LoadFromStream(new MemoryStream(Emit(output)));a.GetType("Consumer",true)!.GetMethod("Run")!.Invoke(null,null).ShouldBe("ok");if(!imported){var model=a.GetType("Model",true)!;var edges=a.GetTypes().SelectMany(t=>t.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly)).SelectMany(Edges);edges.Count(e=>e.Op==OpCodes.Newobj&&e.Target is ConstructorInfo c&&c.DeclaringType==model&&c.GetParameters() is[{ParameterType:var type}]&&type==typeof(int)).ShouldBe(4);}}finally{load.Unload();}
        }
    }

    [Test]
    public void Invalid_marked_constructors_fail_instead_of_falling_back_to_public_zero_and_preserve_healthy_context()
    {
        var cases=new[]{
            "public class Model{[XmlConstructor]public Model(){}[XmlConstructor]public Model(int value){}public int Value{get;}}",
            "public class Model{[XmlConstructor]public Model(){}[XmlConstructor]private Model(int value){}public int Value{get;set;}}",
            "public class Model{public Model(){}[XmlConstructor]public Model(string unused){}public int Value{get;set;}}",
            "public class Model{public Model(){}[XmlConstructor]public Model([System.Runtime.InteropServices.Optional]int value){}public int Value{get;set;}}",
            "public class Model{public Model(){}[XmlConstructor]public Model(int value){}public int Value{get;}public int Extra=>Value;}"
        };
        foreach(var model in cases){var(_,run)=Generate("using CoreXml.Serialization;"+model+"[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}");run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));var text=run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();text.ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);text.ShouldNotContain("partial class Broken",Shouldly.Case.Sensitive);}
        var supportedMarked=new[]{
            "public class Model{public Model(){Values=new();}[XmlConstructor]public Model(System.Collections.Generic.List<int> values){Values=values;}public System.Collections.Generic.List<int> Values{get;}}",
            "public class Base<T>{}public class Model:Base<int>{public Model(){}[XmlConstructor]public Model(int value){Value=value;}public int Value{get;set;}}",
            "public class Child{public Child(){}[XmlConstructor]public Child(int value){Value=value;}public int Value{get;}}public class Model{public Child? Value{get;set;}}"
        };
        foreach(var model in supportedMarked){var(outComp,run)=Generate("using CoreXml.Serialization;"+model+"[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");run.Diagnostics.ShouldBeEmpty();Emit(outComp);}
    }

    [Test]
    public void Foreign_same_short_name_static_and_context_markers_do_not_select_model_argument_constructors()
    {
        const string code="""
            using System;using CoreXml;using CoreXml.Serialization;
            namespace Other{public sealed class XmlConstructorAttribute:Attribute{}}
            public class Model{public Model(){Value=23;}[Other.XmlConstructor]public Model(int value)=>throw new Exception("foreign");public int Value{get;set;}}
            public class StaticModel{[XmlConstructor]static StaticModel(){}public StaticModel(){Value=17;}public int Value{get;set;}}
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(StaticModel))]public partial class C:XmlSerializerContext{[XmlConstructor]public C(){}}
            public static class Consumer{public static string Run(){var c=new C();if(XmlSerializer.Deserialize<Model>("<Model/>",c)!.Value!=23||XmlSerializer.Deserialize<StaticModel>("<StaticModel/>",c)!.Value!=17)throw new Exception("precedence");return "ok";}}
            """;
        var(output,run)=Generate(code);run.Diagnostics.ShouldBeEmpty();var text=run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();text.ShouldContain("static () => new global::Model()",Shouldly.Case.Sensitive);text.ShouldNotContain("static __args",Shouldly.Case.Sensitive);var load=new AssemblyLoadContext("foreignMarker",true);try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));a.GetType("Consumer",true)!.GetMethod("Run")!.Invoke(null,null).ShouldBe("ok");}finally{load.Unload();}
    }

    [Test]
    public void Remaining_scalar_members_execute_in_read_order_for_source_and_imported_Default_and_Metadata_models()
    {
        const string models = """
            [CoreXml.Serialization.XmlRoot("row")]
            public sealed class Model:CoreXml.Serialization.IXmlOnDeserializing,CoreXml.Serialization.IXmlOnDeserialized{
                private int a=99;private string? name="ctor";private bool flag=true;
                public static readonly System.ApplicationException Failure=new("owned setter");public static Model? Last;
                public Model()=>throw new System.Exception("wrong zero");
                [CoreXml.Serialization.XmlConstructor]public Model(int id=7){Id=id;Last=this;Trace.Add("ctor");}
                [CoreXml.Serialization.XmlAttribute("key")]public int Id{get;}
                [CoreXml.Serialization.XmlAttribute("a"),CoreXml.Serialization.XmlPropertyOrder(20)]public int A{get=>a;set{a=value;Trace.Add("a");}}
                [CoreXml.Serialization.XmlElement("name",Namespace="urn:v"),CoreXml.Serialization.XmlPropertyOrder(-10)]public string? Name{get=>name;set{Trace.Add("name");if(value=="fail")throw Failure;name=value;}}
                [CoreXml.Serialization.XmlElement("flag"),CoreXml.Serialization.XmlPropertyOrder(5)]public bool Flag{get=>flag;set{flag=value;Trace.Add("flag");}}
                [CoreXml.Serialization.XmlIgnore]public System.Collections.Generic.List<string> Trace{get;}=new();
                public void OnDeserializing(){Trace.Add("before");name="before";}public void OnDeserialized()=>Trace.Add("after");
            }
            public sealed class TextModel(int id=7){[CoreXml.Serialization.XmlAttribute("id")]public int Id{get;}=id;[CoreXml.Serialization.XmlText]public string Text{get;set;}="ctor";}
            """;
        const string consumer = """
            using System;using System.Linq;using CoreXml;using CoreXml.Serialization;
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(TextModel))]public partial class C:XmlSerializerContext{}
            [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)]
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(TextModel))]public partial class D:XmlSerializerContext{}
            public static class Consumer{public static string Run(){foreach(XmlSerializerContext c in new XmlSerializerContext[]{new C(),new D()}){
                var info=c.GetTypeInfo(typeof(Model))!;if(info.ConstructorParameters.Count!=1||info.Properties.Count!=4||info.ConstructorParameters[0].Name!="key"||info.ConstructorParameters[0].Set!=null||info.Properties.Count(p=>p.Set!=null)!=3)throw new Exception("metadata subset");
                var m=XmlSerializer.Deserialize<Model>("<row a='2' key='3'><flag>false</flag><name xmlns='urn:v'>A&amp;B</name></row>",c)!;
                if(m.Id!=3||m.A!=2||m.Flag||m.Name!="A&B"||!m.Trace.SequenceEqual(new[]{"ctor","before","a","flag","name","after"}))throw new Exception("encounter order");
                var absent=XmlSerializer.Deserialize<Model>("<row/>",c)!;if(absent.Id!=7||absent.A!=99||!absent.Flag||absent.Name!="before"||!absent.Trace.SequenceEqual(new[]{"ctor","before","after"}))throw new Exception("absence");
                var empty=XmlSerializer.Deserialize<Model>("<row a='0'><name xmlns='urn:v'/><flag>false</flag></row>",c)!;if(empty.A!=0||empty.Flag||empty.Name!="")throw new Exception("presence");
                if(XmlSerializer.Deserialize<Model>("<row><name xmlns='urn:v' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></row>",c)!.Name!=null)throw new Exception("nil");
                try{XmlSerializer.Deserialize<Model>("<row a='2'><name xmlns='urn:v'>fail</name><flag>false</flag></row>",c);throw new Exception("missing setter failure");}catch(ApplicationException e){if(!ReferenceEquals(e,Model.Failure)||Model.Last!.A!=2||!Model.Last.Flag||Model.Last.Trace.Contains("after"))throw new Exception("fault phase");}
                var t=XmlSerializer.Deserialize<TextModel>("<TextModel/>",c)!;if(t.Id!=7||t.Text!="")throw new Exception("empty text present");
            }return "ok";}}
            """;
        var component=CSharpCompilation.Create("RemainingModels",[CSharpSyntaxTree.ParseText(models)],References,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,nullableContextOptions:NullableContextOptions.Enable));var image=Emit(component);
        foreach(bool imported in new[]{false,true})
        {
            var refs=imported?References.Append(MetadataReference.CreateFromImage(image)):References;int at=consumer.IndexOf("[XmlSerializable",StringComparison.Ordinal);
            var(output,run)=Generate(imported?consumer:consumer[..at]+models+consumer[at..],refs);run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
            run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldAllMatch(s=>{var text=s.SourceText.ToString();text.ShouldContain("static __args => new global::Model",Shouldly.Case.Sensitive);text.ShouldContain("o).Name = (",Shouldly.Case.Sensitive);text.ShouldNotContain("o).Id = (",Shouldly.Case.Sensitive);});
            var load=new AssemblyLoadContext("remaining"+imported,true);
            try{if(imported)load.LoadFromStream(new MemoryStream(image));var a=load.LoadFromStream(new MemoryStream(Emit(output)));a.GetType("Consumer",true)!.GetMethod("Run")!.Invoke(null,null).ShouldBe("ok");if(!imported){var model=a.GetType("Model",true)!;var edges=a.GetTypes().SelectMany(t=>t.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly)).SelectMany(Edges).ToArray();edges.Count(e=>e.Op==OpCodes.Newobj&&e.Target is ConstructorInfo c&&c.DeclaringType==model&&c.GetParameters().Length==1).ShouldBe(2);foreach(string name in new[]{"A","Name","Flag"})edges.Count(e=>e.Target==model.GetProperty(name)!.SetMethod).ShouldBe(2);}}
            finally{load.Unload();}
        }
    }

    [Test]
    public void Invalid_remaining_setters_and_nested_plans_reject_without_losing_a_healthy_context()
    {
        foreach(string extra in new[]{"public int Extra{get;}","public int Extra{get;private set;}","public int Extra{get;private init;}","public int Extra{get;[System.Obsolete(\"no\",true)]set;}"})
        {
            string code="using CoreXml.Serialization;public class Model{public Model(){}[XmlConstructor]public Model(int id){Id=id;}public int Id{get;}"+extra+"}[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}";
            var(_,run)=Generate(code);run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));string text=run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();text.ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);text.ShouldNotContain("partial class Broken",Shouldly.Case.Sensitive);
        }
        var(listOut,listRun)=Generate("using CoreXml.Serialization;public class Model{public Model(){}[XmlConstructor]public Model(int id){Id=id;}public int Id{get;}public System.Collections.Generic.List<int> Extra{get;set;}=new();}[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");listRun.Diagnostics.ShouldBeEmpty();Emit(listOut);
        var(nestedOut,nested)=Generate("using CoreXml.Serialization;public class Child(int id){public int Id{get;}=id;public int Extra{get;set;}}public class Parent{public Child? Child{get;set;}}[XmlSerializable(typeof(Parent))]public partial class C:XmlSerializerContext{}");nested.Diagnostics.ShouldBeEmpty();Emit(nestedOut);
    }

    [Test]
    public void Remaining_plans_bound_total_slots_and_require_globally_available_Core()
    {
        foreach(int count in new[]{32,33})
        {
            string code="using CoreXml.Serialization;public class Model(int id){public int Id{get;}=id;"+string.Concat(Enumerable.Range(1,count-1).Select(i=>"public int P"+i+"{get;set;}=99;"))+"}[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}";
            var(output,run)=Generate(code);if(count==33){run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();continue;}run.Diagnostics.ShouldBeEmpty();
            var load=new AssemblyLoadContext("remaining32",true);try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));var type=a.GetType("Model",true)!;var c=(XmlSerializerContext)Activator.CreateInstance(a.GetType("C",true)!)!;c.GetTypeInfo(type)!.ConstructorParameters.ShouldHaveSingleItem();var m=XmlSerializer.Deserialize("<Model><P31>3</P31></Model>",type,c)!;type.GetProperty("P31")!.GetValue(m).ShouldBe(3);type.GetProperty("P1")!.GetValue(m).ShouldBe(99);}finally{load.Unload();}
        }
        var core=References.Single(r=> string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal));var refs=References.Where(r=>r!=core).Append(core.WithProperties(core.Properties.WithAliases(["xml"])));
        var(_,hidden)=Generate("extern alias xml;using xml::CoreXml.Serialization;public class Model(int id){public int Id{get;}=id;public int Extra{get;set;}}[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}",refs);hidden.Diagnostics.ShouldNotBeEmpty();hidden.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));hidden.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }

    [Test]
    public void Source_known_hierarchies_emit_derived_calls_and_inherited_accessors_in_both_modes()
    {
        const string code = """
            using System;using System.Linq;using System.Collections.Generic;using CoreXml;using CoreXml.Serialization;using Parent=N.Middle;
            namespace N{
                [XmlRoot("hierarchy",Namespace="urn:h"),XmlUnmappedMemberHandling(XmlUnmappedMemberHandling.Disallow)]
                public abstract class Base:IXmlOnDeserializing,IXmlOnDeserialized{
                    private readonly int id;[XmlConstructor]protected Base(int id){this.id=id;Trace.Add("base:"+id);}
                    [XmlAttribute("id"),XmlRequired,XmlPropertyOrder(5)]public int Id{get=>id;set=>throw new Exception("bound base setter");}
                    [XmlIgnore]public List<string> Trace{get;}=new();public void OnDeserializing()=>Trace.Add("before");public void OnDeserialized()=>Trace.Add("after");
                }
                public class Middle(int id):Base(id){private int amount=99;public static readonly ApplicationException Failure=new("owned base setter");
                    [XmlElement("amount",Namespace="urn:v"),XmlPropertyOrder(20)]public int Amount{get=>amount;set{Trace.Add("amount");if(value==-1)throw Failure;amount=value;}}
            }
            }
            public sealed class Model:Parent{
                private bool flag=true;public static Model? Last;public Model():base(-1)=>throw new Exception("wrong zero");
                [XmlConstructor]public Model(int id=7,string? name="fallback"):base(id){Name=name;Last=this;Trace.Add("derived:"+name);}
                [XmlElement("name",Namespace="urn:n"),XmlPropertyOrder(-10)]public string? Name{get;}
                [XmlAttribute("enabled"),XmlPropertyOrder(0)]public bool Flag{get=>flag;set{Trace.Add("flag");flag=value;}}
            }
            public abstract class TextBase(int id){[XmlAttribute("id")]public int Id{get;}=id;}
            public class TextModel(int id=7):TextBase(id){[XmlText]public string Text{get;set;}="ctor";}
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(TextModel))]public partial class C:XmlSerializerContext{}
            [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)]
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(TextModel))]public partial class D:XmlSerializerContext{}
            public static class Consumer{public static string Run(){foreach(XmlSerializerContext c in new XmlSerializerContext[]{new C(),new D()}){
                var info=c.GetTypeInfo(typeof(Model))!;if(info.ConstructorParameters.Count!=2||info.ConstructorParameters[0].Name!="id"||info.ConstructorParameters.Any(p=>p.Set!=null)||info.UnmappedMemberHandling!=null)throw new Exception("metadata");
                var m=XmlSerializer.Deserialize<Model>("<h:hierarchy xmlns:h='urn:h' enabled='false' id='3'><v:amount xmlns:v='urn:v'>2</v:amount><n:name xmlns:n='urn:n'>A&amp;B</n:name></h:hierarchy>",c)!;
                if(m.Id!=3||m.Name!="A&B"||m.Amount!=2||m.Flag||!m.Trace.SequenceEqual(new[]{"base:3","derived:A&B","before","flag","amount","after"}))throw new Exception("binding/order");
                var empty=XmlSerializer.Deserialize<Model>("<hierarchy xmlns='urn:h' id='0'><unknown/></hierarchy>",c)!;if(empty.Id!=0||empty.Name!="fallback"||empty.Amount!=99||!empty.Flag)throw new Exception("absence/policy");
                if(XmlSerializer.Deserialize<TextModel>("<TextModel/>",c)!.Text!="")throw new Exception("text");
                try{XmlSerializer.Deserialize<Model>("<hierarchy xmlns='urn:h' id='3'><amount xmlns='urn:v'>-1</amount></hierarchy>",c);throw new Exception("missing fault");}catch(ApplicationException e){if(!ReferenceEquals(e,N.Middle.Failure)||Model.Last!.Trace.Contains("after"))throw new Exception("fault phase");}
            }return "ok";}}
            """;
        var(output,run)=Generate(code);run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);
        run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldAllMatch(s=>{string text=s.SourceText.ToString();text.ShouldContain("global::N.Base",Shouldly.Case.Sensitive);text.ShouldContain("global::N.Middle",Shouldly.Case.Sensitive);text.ShouldContain("static __args => new global::Model",Shouldly.Case.Sensitive);text.ShouldNotContain("o).Id = (",Shouldly.Case.Sensitive);});
        var load=new AssemblyLoadContext("sourcehierarchy",true);
        try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));a.GetType("Consumer",true)!.GetMethod("Run")!.Invoke(null,null).ShouldBe("ok");var model=a.GetType("Model",true)!;var b=a.GetType("N.Base",true)!;var middle=a.GetType("N.Middle",true)!;var edges=a.GetTypes().SelectMany(t=>t.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly)).SelectMany(Edges).ToArray();edges.Count(e=>e.Op==OpCodes.Newobj&&e.Target is ConstructorInfo c&&c.DeclaringType==model&&c.GetParameters().Length==2).ShouldBe(2);edges.Any(e=>e.Op==OpCodes.Newobj&&e.Target.DeclaringType==b).ShouldBeFalse();edges.Any(e=>e.Target==b.GetProperty("Id")!.SetMethod).ShouldBeFalse();edges.Count(e=>e.Target==middle.GetProperty("Amount")!.SetMethod).ShouldBe(2);edges.Count(e=>e.Target==model.GetProperty("Flag")!.SetMethod).ShouldBe(2);}
        finally{load.Unload();}
    }

    [Test]
    public void Hierarchy_name_reuse_and_unadmitted_bases_fail_without_losing_a_healthy_context()
    {
        string[] cases={
            "public class B(int id){public virtual int Id{get;}=id;}public class Model(int id):B(id){public override int Id=>base.Id;}",
            "public class B(int id){public int Id{get;}=id;}public class Model(int id):B(id){public new int Id=>base.Id;}",
            "public class B(int id){public int Id{get;}=id;}public class Model(int id):B(id){private new int Id=>base.Id;}",
            "public class B(int id){public int Id{get;}=id;}public class Model(int id):B(id){public static new int Id=>23;}",
            "public class B(int id){public int Id{get;}=id;}public class Model(int id):B(id){[XmlIgnore]public new int Id=>base.Id;}",
            "public class B(int id){public int Id{get;}=id;}public class Model(int id):B(id){[System.Runtime.CompilerServices.IndexerName(\"Id\")]public int this[int i]=>i;}",
            "public class B(int id){public int Id{get;}=id;public required int Extra=23;}public class Model(int id):B(id);",
            "public class B(int id){public int Id{get;}=id;public int Extra{get;private init;}}public class Model(int id):B(id);"
        };
        foreach(string model in cases){var(_,run)=Generate("using CoreXml.Serialization;"+model+"[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}");run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));string text=run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();text.ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);text.ShouldNotContain("partial class Broken",Shouldly.Case.Sensitive);}
        foreach(string model in new[]{"public class B<T>{}public class Model(int id):B<int>{public int Id{get;}=id;}","public class Outer{public class B(int id){public int Id{get;}=id;}}public class Model(int id):Outer.B(id);"}){var(o,r)=Generate("using CoreXml.Serialization;"+model+"[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");r.Diagnostics.ShouldBeEmpty();Emit(o);}
        var(nestedOut,nested)=Generate("using CoreXml.Serialization;public class B(int id){public int Id{get;}=id;}public class Child(int id):B(id);public class Parent{public Child? Child{get;set;}}[XmlSerializable(typeof(Parent))]public partial class C:XmlSerializerContext{}");nested.Diagnostics.ShouldBeEmpty();Emit(nestedOut);
    }

    [Test]
    public void Imported_argument_hierarchies_are_rejected_while_imported_legacy_zero_stays_supported()
    {
        const string models="public class B{protected B(int id){Id=id;}public int Id{get;}}public class Model(int id):B(id);public class Legacy:B{public Legacy():base(23){}}";
        var component=CSharpCompilation.Create("ImportedHierarchy",[CSharpSyntaxTree.ParseText(models)],References,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,nullableContextOptions:NullableContextOptions.Enable));byte[] image=Emit(component);var refs=References.Append(MetadataReference.CreateFromImage(image));
        foreach(bool importedRoot in new[]{false,true})
        {
            string source="using CoreXml.Serialization;"+(importedRoot?"":"public class SourceModel(int id):B(id);")+"[XmlSerializable(typeof("+(importedRoot?"Model":"SourceModel")+"))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}";
            var(_,run)=Generate(source,refs);run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));string text=run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();text.ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);text.ShouldNotContain("partial class Broken",Shouldly.Case.Sensitive);
        }
        var(output,legacy)=Generate("using CoreXml.Serialization;[XmlSerializable(typeof(Legacy))]public partial class C:XmlSerializerContext{}",refs);legacy.Diagnostics.ShouldBeEmpty();var load=new AssemblyLoadContext("legacyImportedHierarchy",true);
        try{load.LoadFromStream(new MemoryStream(image));var a=load.LoadFromStream(new MemoryStream(Emit(output)));var c=(XmlSerializerContext)Activator.CreateInstance(a.GetType("C",true)!)!;var type=c.GetTypeInfo(load.Assemblies.Single(x=> string.Equals(x.GetName().Name, "ImportedHierarchy", StringComparison.Ordinal)).GetType("Legacy",true)!)!.Type;var value=XmlSerializer.Deserialize("<Legacy/>",type,c)!;type.GetProperty("Id")!.GetValue(value).ShouldBe(23);c.GetTypeInfo(type)!.CreateObjectWithArgs.ShouldBeNull();}
        finally{load.Unload();}
    }

    [Test]
    public void Total_inherited_slots_are_bounded_and_same_level_indexer_overloads_remain_unmapped()
    {
        foreach(int count in new[]{32,33})
        {
            string model="public class B(int id){public int Id{get;}=id;}public class Model(int id):B(id){"+string.Concat(Enumerable.Range(1,count-1).Select(i=>"public int P"+i+"{get;set;}=99;"))+"}";
            var component=CSharpCompilation.Create("RuntimeHierarchy"+count,[CSharpSyntaxTree.ParseText(model)],References,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));var runtimeLoad=new AssemblyLoadContext("runtimeHierarchy"+count,true);
            try{var a=runtimeLoad.LoadFromStream(new MemoryStream(Emit(component)));var type=a.GetType("Model",true)!;if(count==33)ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(()=>XmlSerializer.Deserialize("<Model/>",type));else{var value=XmlSerializer.Deserialize("<Model><P31>3</P31></Model>",type)!;type.GetProperty("P31")!.GetValue(value).ShouldBe(3);type.GetProperty("P1")!.GetValue(value).ShouldBe(99);}}
            finally{runtimeLoad.Unload();}
            var(output,run)=Generate("using CoreXml.Serialization;"+model+"[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");if(count==33){run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();continue;}run.Diagnostics.ShouldBeEmpty();var load=new AssemblyLoadContext("sourceHierarchy32",true);
            try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));var type=a.GetType("Model",true)!;var c=(XmlSerializerContext)Activator.CreateInstance(a.GetType("C",true)!)!;c.GetTypeInfo(type)!.Properties.Count.ShouldBe(32);c.GetTypeInfo(type)!.ConstructorParameters.ShouldHaveSingleItem();var v=XmlSerializer.Deserialize("<Model><P31>3</P31></Model>",type,c)!;type.GetProperty("P31")!.GetValue(v).ShouldBe(3);}
            finally{load.Unload();}
        }
        var(_,indexers)=Generate("using CoreXml.Serialization;public class B(int id){public int Id{get;}=id;}public class Model(int id):B(id){public int this[int i]=>i;public int this[string s]=>s.Length;}[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");indexers.Diagnostics.ShouldBeEmpty();
    }

    [Test]
    public void Initializer_slots_execute_source_and_flat_imported_Default_Metadata_with_direct_initializer_opcodes()
    {
        const string models="""
            public sealed class Model:IXmlOnDeserializing,IXmlOnDeserialized{
                private readonly int id;private int zeta=99;private bool alpha=true;private string? text="seed";private int plain=99;public static Model? Last;public static readonly ApplicationException Failure=new("owned init");
                [XmlConstructor]public Model(int id=7){this.id=id;Last=this;Trace.Add("ctor:"+id);}
                [XmlPropertyOrder(5)]public int Id{get=>id;init=>throw new Exception("bound init replay");}
                [XmlPropertyOrder(-20)]public int Zeta{get=>zeta;init{Trace.Add("zeta");zeta=value;}}
                public bool Alpha{get=>alpha;init{Trace.Add("alpha");alpha=value;}}
                [XmlElement("wire_event"),XmlPropertyOrder(-30)]public string? @event{get=>text;init{Trace.Add("event");if(value=="fail")throw Failure;text=value;}}
                public int Plain{get=>plain;set{Trace.Add("plain");plain=value;}}
                [XmlIgnore]public List<string> Trace{get;}=new();public void OnDeserializing()=>Trace.Add("before");public void OnDeserialized()=>Trace.Add("after");
            }
            """;
        const string head="using System;using System.Linq;using System.Collections.Generic;using CoreXml;using CoreXml.Serialization;";
        const string consumer="""
            [XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}
            [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)][XmlSerializable(typeof(Model))]public partial class D:XmlSerializerContext{}
            public static class Consumer{public static string Run(){foreach(XmlSerializerContext c in new XmlSerializerContext[]{new C(),new D()}){
                var info=c.GetTypeInfo(typeof(Model))!;if(info.ConstructorParameters.Count!=4||!info.ConstructorParameters.Select(p=>p.Name).SequenceEqual(new[]{"Id","Alpha","Zeta","wire_event"})||info.ConstructorParameters.Any(p=>p.Set!=null)||info.Properties.Count(p=>p.Set!=null)!=1)throw new Exception("logicalslots");
                var p=XmlSerializer.Deserialize<Model>("<Model><Plain>2</Plain><wire_event>A&amp;B</wire_event><Zeta>4</Zeta><Id>3</Id><Alpha>false</Alpha></Model>",c)!;if(p.Id!=3||p.Alpha||p.Zeta!=4||p.@event!="A&B"||p.Plain!=2||!p.Trace.SequenceEqual(new[]{"ctor:3","alpha","zeta","event","before","plain","after"}))throw new Exception("phase/order");
                p=XmlSerializer.Deserialize<Model>("<Model/>",c)!;if(p.Id!=7||p.Alpha||p.Zeta!=0||p.@event!=null||p.Plain!=99||!p.Trace.SequenceEqual(new[]{"ctor:7","alpha","zeta","event","before","after"}))throw new Exception("typedfallback");
                try{XmlSerializer.Deserialize<Model>("<Model><Plain>2</Plain><wire_event>fail</wire_event></Model>",c);throw new Exception("missing fault");}catch(ApplicationException e){if(!ReferenceEquals(e,Model.Failure)||Model.Last!.Plain!=99||Model.Last.Trace.Contains("before")||Model.Last.Trace.Contains("after"))throw new Exception("direct init fault");}
            }return "ok";}}
            """;
        var component=CSharpCompilation.Create("InitSlotModels",[CSharpSyntaxTree.ParseText(head+models)],References,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,nullableContextOptions:NullableContextOptions.Enable));var image=Emit(component);
        foreach(bool imported in new[]{false,true})
        {
            var refs=imported?References.Append(MetadataReference.CreateFromImage(image)):References;var(output,run)=Generate(head+(imported?"":models)+consumer,refs);run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldAllMatch(s=>{string t=s.SourceText.ToString();t.ShouldContain("@event = (string?)__args[3]!",Shouldly.Case.Sensitive);t.ShouldNotContain("o).Id = (",Shouldly.Case.Sensitive);});var load=new AssemblyLoadContext("initSlots"+imported,true);
            try{if(imported)load.LoadFromStream(new MemoryStream(image));var a=load.LoadFromStream(new MemoryStream(Emit(output)));a.GetType("Consumer",true)!.GetMethod("Run")!.Invoke(null,null).ShouldBe("ok");if(!imported){var model=a.GetType("Model",true)!;var edges=a.GetTypes().SelectMany(t=>t.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly)).SelectMany(Edges).ToArray();edges.Count(e=>e.Op==OpCodes.Newobj&&e.Target is ConstructorInfo c&&c.DeclaringType==model&&c.GetParameters().Length==1).ShouldBe(2);foreach(string name in new[]{"Alpha","Zeta","event"})edges.Count(e=>e.Target==model.GetProperty(name)!.SetMethod).ShouldBe(2);edges.Any(e=>e.Target==model.GetProperty("Id")!.SetMethod).ShouldBeFalse();}}
            finally{load.Unload();}
        }
    }

    [Test]
    public void Initializer_typed_defaults_required_and_Text_are_real_values_in_both_generated_modes()
    {
        const string code="""
            using System;using CoreXml;using CoreXml.Serialization;
            public enum E{One=1}public sealed class Model(int id=7){public int Id{get;}=id;public E Kind{get;init;}=E.One;public E? Optional{get;init;}=E.One;public Memory<byte> Memory{get;init;}=new byte[]{1};public Memory<byte>? OptionalMemory{get;init;}=new byte[]{1};public decimal Money{get;init;}=1m;public double Double{get;init;}=1d;public float Single{get;init;}=1f;public DateTime Date{get;init;}=new(123);public Guid Guid{get;init;}=new("11111111-1111-1111-1111-111111111111");}
            public sealed class TextModel(int id=7){[XmlAttribute("id")]public int Id{get;}=id;[XmlText]public string Text{get;init;}="seed";}
            public sealed class RequiredModel{public static int Created;public RequiredModel(int id=7){Id=id;Created++;}public int Id{get;}[XmlRequired]public string? Value{get;init;}="seed";}
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(TextModel))][XmlSerializable(typeof(RequiredModel))]public partial class C:XmlSerializerContext{}
            [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)][XmlSerializable(typeof(Model))][XmlSerializable(typeof(TextModel))][XmlSerializable(typeof(RequiredModel))]public partial class D:XmlSerializerContext{}
            public static class Consumer{public static string Run(){foreach(XmlSerializerContext c in new XmlSerializerContext[]{new C(),new D()}){
                var p=XmlSerializer.Deserialize<Model>("<Model/>",c)!;if(p.Id!=7||p.Kind!=0||p.Optional!=null||!p.Memory.IsEmpty||p.OptionalMemory!=null||p.Money!=0||BitConverter.DoubleToInt64Bits(p.Double)!=0||BitConverter.SingleToInt32Bits(p.Single)!=0||p.Date!=default||p.Guid!=Guid.Empty)throw new Exception("zero");if(XmlSerializer.Deserialize<TextModel>("<TextModel/>",c)!.Text!="")throw new Exception("text");
                int before=RequiredModel.Created;try{XmlSerializer.Deserialize<RequiredModel>("<RequiredModel/>",c);throw new Exception("required missing");}catch(CoreXml.XmlProcessingException){}if(RequiredModel.Created!=before)throw new Exception("early creator");if(XmlSerializer.Deserialize<RequiredModel>("<RequiredModel><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></RequiredModel>",c)!.Value!=null)throw new Exception("nil");
            }return "ok";}}
            """;
        var(output,run)=Generate(code);run.Diagnostics.ShouldBeEmpty();var load=new AssemblyLoadContext("initZeros",true);try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));a.GetType("Consumer",true)!.GetMethod("Run")!.Invoke(null,null).ShouldBe("ok");}finally{load.Unload();}
    }

    [Test]
    public void Invalid_initializer_visibility_obsolete_or_rebound_member_rejects_with_healthy_siblings_without_widening_zero_or_nested()
    {
        string[] models={
            "public class Model{public int Value{get;private init;}}",
            "public class Model{[XmlConstructor]public Model(){}public int Value{get;init;}}",
            "public class Model(int id){public int Id{get;}=id;public int Extra{get;private init;}}",
            "public class Model(int id){public int Id{get;}=id;public required int Extra=23;}",
            "public class Model(int id){public int Id{get;}=id;public int Extra{get;[System.Obsolete(\"no\",true)]init;}}",
            "public class B(int id){public int Id{get;}=id;public int Extra{get;init;}}public class Model(int id):B(id){public new int Extra;}"
        };
        foreach(string model in models){var(_,run)=Generate("using CoreXml.Serialization;"+model+"[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}");run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);}
        var(genBaseOut,genBaseRun)=Generate("using CoreXml.Serialization;public class B<T>{}public class Model(int id):B<int>{public int Id{get;}=id;public int Extra{get;init;}}[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");genBaseRun.Diagnostics.ShouldBeEmpty();Emit(genBaseOut);
        var(nestedOut,nested)=Generate("using CoreXml.Serialization;public class Child(int id){public int Id{get;}=id;public int Extra{get;init;}}public class Parent{public Child? Child{get;set;}}[XmlSerializable(typeof(Parent))]public partial class C:XmlSerializerContext{}");nested.Diagnostics.ShouldBeEmpty();Emit(nestedOut);
        var(_,bound)=Generate("using CoreXml.Serialization;public class Model{private readonly int id;public Model(int id){this.id=id;}public int Id{get=>id;[System.Obsolete(\"unused\",true)]init=>throw new System.Exception();}}[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");bound.Diagnostics.ShouldBeEmpty();
        const string imported="public class B(int id){public int Id{get;}=id;public int Extra{get;init;}}public class Model(int id):B(id);";var component=CSharpCompilation.Create("ImportedInitHierarchy",[CSharpSyntaxTree.ParseText(imported)],References,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));var refs=References.Append(MetadataReference.CreateFromImage(Emit(component)));var(_,pe)=Generate("using CoreXml.Serialization;[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}",refs);pe.Diagnostics.ShouldNotBeEmpty();pe.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));
    }

    [Test]
    public void Initializer_total_slots_and_source_known_hierarchies_are_bounded_and_globally_bound()
    {
        foreach(int count in new[]{32,33}){string code="using CoreXml.Serialization;public class Model(int id){public int Id{get;}=id;"+string.Concat(Enumerable.Range(1,count-1).Select(i=>"public int P"+i+"{get;init;}=99;"))+"}[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}";var(output,run)=Generate(code);if(count==33){run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();var component=CSharpCompilation.Create("Init33",[CSharpSyntaxTree.ParseText(code[..code.IndexOf("[XmlSerializable",StringComparison.Ordinal)])],References,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));var rejected=new AssemblyLoadContext("init33",true);try{var a=rejected.LoadFromStream(new MemoryStream(Emit(component)));ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(()=>XmlSerializer.Deserialize("<Model/>",a.GetType("Model",true)!));}finally{rejected.Unload();}continue;}run.Diagnostics.ShouldBeEmpty();var load=new AssemblyLoadContext("init32",true);try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));var type=a.GetType("Model",true)!;var c=(XmlSerializerContext)Activator.CreateInstance(a.GetType("C",true)!)!;c.GetTypeInfo(type)!.ConstructorParameters.Count.ShouldBe(32);var p=XmlSerializer.Deserialize("<Model><P31>3</P31></Model>",type,c)!;type.GetProperty("P31")!.GetValue(p).ShouldBe(3);type.GetProperty("P1")!.GetValue(p).ShouldBe(0);var reflected=XmlSerializer.Deserialize("<Model/>",type)!;type.GetProperty("P1")!.GetValue(reflected).ShouldBe(0);}
            finally{load.Unload();}}
        const string hierarchy="""
            using System;using CoreXml;using CoreXml.Serialization;
            public abstract class B(int id){public int Id{get;}=id;public int Zeta{get;init;}=99;}
            public class Model(int id=7):B(id){public bool Alpha{get;init;}=true;}
            [XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}
            [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)][XmlSerializable(typeof(Model))]public partial class D:XmlSerializerContext{}
            public static class Consumer{public static string Run(){foreach(XmlSerializerContext c in new XmlSerializerContext[]{new C(),new D()}){var p=XmlSerializer.Deserialize<Model>("<Model><Zeta>3</Zeta></Model>",c)!;if(p.Id!=7||p.Alpha||p.Zeta!=3||c.GetTypeInfo(typeof(Model))!.ConstructorParameters.Count!=3)throw new Exception("hierarchy");}return "ok";}}
            """;
        var(result,good)=Generate(hierarchy);good.Diagnostics.ShouldBeEmpty();var hl=new AssemblyLoadContext("initHierarchy",true);try{var a=hl.LoadFromStream(new MemoryStream(Emit(result)));a.GetType("Consumer",true)!.GetMethod("Run")!.Invoke(null,null).ShouldBe("ok");}finally{hl.Unload();}
        var core=References.Single(r=> string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal));var alias=References.Where(r=>r!=core).Append(core.WithProperties(core.Properties.WithAliases(["xml"])));var(_,foreign)=Generate("extern alias xml;public class Model(int id){public int Id{get;}=id;public int Extra{get;init;}}[xml::CoreXml.Serialization.XmlSerializable(typeof(Model))]public partial class C:xml::CoreXml.Serialization.XmlSerializerContext{}",alias);foreign.Diagnostics.ShouldNotBeEmpty();foreign.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));
    }

    [Test]
    public void Genuine_Sets_required_source_and_flat_PE_roots_execute_both_modes_without_bound_setter_replay()
    {
        const string head="using System;using System.Linq;using System.Collections.Generic;using System.Diagnostics.CodeAnalysis;using CoreXml;using CoreXml.Serialization;";
        const string models="""
            public sealed class Model:IXmlOnDeserializing,IXmlOnDeserialized{
                private readonly int id;private bool alpha=true;private string? text="seed";private string? name="ctor";public static Model? Last;public static readonly ApplicationException Failure=new("owned required init");
                [SetsRequiredMembers]public Model()=>throw new Exception("wrong zero");[XmlConstructor,SetsRequiredMembers]public Model(int id=7){this.id=id;Last=this;Trace.Add("ctor:"+id);}
                public required int Id{get=>id;init=>throw new Exception("bound required replay");}
                public required bool Alpha{get=>alpha;init{Trace.Add("alpha");alpha=value;}}
                [XmlElement("wire_event")]public required string? @event{get=>text;init{Trace.Add("event");if(value=="fail")throw Failure;text=value;}}
                public required string? Name{get=>name;set{Trace.Add("name");name=value;}}
                [XmlIgnore]public List<string> Trace{get;}=new();public void OnDeserializing(){Trace.Add("before");name="before";}public void OnDeserialized()=>Trace.Add("after");
            }
            """;
        const string consumer="""
            [XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}
            [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)][XmlSerializable(typeof(Model))]public partial class D:XmlSerializerContext{}
            public static class Consumer{public static string Run(){foreach(XmlSerializerContext c in new XmlSerializerContext[]{new C(),new D()}){
                var info=c.GetTypeInfo(typeof(Model))!;if(info.ConstructorParameters.Count!=3||!info.ConstructorParameters.Select(p=>p.Name).SequenceEqual(new[]{"Id","Alpha","wire_event"})||info.ConstructorParameters.Any(p=>p.Set!=null)||info.Properties.Any(p=>p.IsRequired))throw new Exception("slots/presence");
                var p=XmlSerializer.Deserialize<Model>("<Model><Name>N</Name><wire_event>A&amp;B</wire_event><Id>3</Id><Alpha>false</Alpha></Model>",c)!;if(p.Id!=3||p.Alpha||p.@event!="A&B"||p.Name!="N"||!p.Trace.SequenceEqual(new[]{"ctor:3","alpha","event","before","name","after"}))throw new Exception("phase");
                p=XmlSerializer.Deserialize<Model>("<Model/>",c)!;if(p.Id!=7||p.Alpha||p.@event!=null||p.Name!="before"||!p.Trace.SequenceEqual(new[]{"ctor:7","alpha","event","before","after"}))throw new Exception("absence");
                if(XmlSerializer.Deserialize<Model>("<Model><Name xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>",c)!.Name!=null)throw new Exception("not nullable enforcement");
                try{XmlSerializer.Deserialize<Model>("<Model><Name>N</Name><wire_event>fail</wire_event></Model>",c);throw new Exception("missing fault");}catch(ApplicationException e){if(!ReferenceEquals(e,Model.Failure)||Model.Last!.Trace.Contains("before")||Model.Last.Name!="ctor")throw new Exception("init fault");}
            }var r=XmlSerializer.Deserialize<Model>("<Model/>")!;if(r.Id!=7||r.Alpha||r.@event!=null||r.Name!="before")throw new Exception("reflection on same source/PE");return "ok";}}
            """;
        var component=CSharpCompilation.Create("RequiredSlotModels",[CSharpSyntaxTree.ParseText(head+models)],References,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,nullableContextOptions:NullableContextOptions.Enable));byte[] image=Emit(component);
        foreach(bool imported in new[]{false,true})
        {
            var refs=imported?References.Append(MetadataReference.CreateFromImage(image)):References;var(output,run)=Generate(head+(imported?"":models)+consumer,refs);run.Diagnostics.ShouldBeEmpty();run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2);run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldAllMatch(s=>{string text=s.SourceText.ToString();text.ShouldContain("@event = (string?)__args[2]!",Shouldly.Case.Sensitive);text.ShouldNotContain("o).Id = (",Shouldly.Case.Sensitive);text.ShouldNotContain("Id = (int)__args",Shouldly.Case.Sensitive);});var load=new AssemblyLoadContext("requiredSlots"+imported,true);
            try{if(imported)load.LoadFromStream(new MemoryStream(image));var a=load.LoadFromStream(new MemoryStream(Emit(output)));a.GetType("Consumer",true)!.GetMethod("Run")!.Invoke(null,null).ShouldBe("ok");if(!imported){var model=a.GetType("Model",true)!;var edges=a.GetTypes().SelectMany(t=>t.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly)).SelectMany(Edges).ToArray();edges.Count(e=>e.Op==OpCodes.Newobj&&e.Target is ConstructorInfo c&&c.DeclaringType==model&&c.GetParameters().Length==1).ShouldBe(2);foreach(string name in new[]{"Alpha","event","Name"})edges.Count(e=>e.Target==model.GetProperty(name)!.SetMethod).ShouldBe(2);edges.Any(e=>e.Target==model.GetProperty("Id")!.SetMethod).ShouldBeFalse();}}
            finally{load.Unload();}
        }
    }

    [Test]
    public void Required_inherited_properties_XmlRequired_and_Text_retain_presence_and_transport_contracts()
    {
        const string code="""
            using System;using System.IO;using System.Text;using System.Linq;using System.Diagnostics.CodeAnalysis;using CoreXml;using CoreXml.Serialization;
            public abstract class B{protected B(int id){Id=id;}[XmlAttribute("key")]public required int Id{get;init;}}
            public sealed class Model:B{[SetsRequiredMembers]public Model(int id=7):base(id){Name="ctor";}public required int Zeta{get;init;}=99;public required string? Name{get;set;}}
            public sealed class NonNullable{[SetsRequiredMembers]public NonNullable(int id=7){Id=id;Value="ctor";}public int Id{get;}public required string Value{get;set;}}
            public sealed class Explicit{public static int Created;[SetsRequiredMembers]public Explicit(int id=7){Id=id;Created++;Value="ctor";}public int Id{get;}[XmlRequired]public required string? Value{get;init;}}
            public sealed class TextModel{[SetsRequiredMembers]public TextModel(int id=7){Id=id;Text="seed";}[XmlAttribute("id")]public int Id{get;}[XmlText,XmlRequired]public required string Text{get;init;}}
            [XmlSerializable(typeof(Model))][XmlSerializable(typeof(Explicit))][XmlSerializable(typeof(TextModel))][XmlSerializable(typeof(NonNullable))]public partial class C:XmlSerializerContext{}
            [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)][XmlSerializable(typeof(Model))][XmlSerializable(typeof(Explicit))][XmlSerializable(typeof(TextModel))][XmlSerializable(typeof(NonNullable))]public partial class D:XmlSerializerContext{}
            public static class Consumer{static void Row(Model? p){if(p?.Id!=3||p.Zeta!=4||p.Name!="ctor")throw new Exception("values");}public static string Run(){foreach(XmlSerializerContext c in new XmlSerializerContext[]{new C(),new D()}){
                const string wire="<Model key='3'><Zeta>4</Zeta></Model>";Row(XmlSerializer.Deserialize<Model>(wire,c));Row((Model?)XmlSerializer.Deserialize(wire,typeof(Model),c));Row(XmlSerializer.Deserialize<Model>(wire.AsSpan(),c));Row(XmlSerializer.Deserialize<Model>(Encoding.UTF8.GetBytes(wire).AsSpan(),c));using var stream=new MemoryStream(Encoding.UTF8.GetBytes(wire));Row(XmlSerializer.Deserialize<Model>(stream,c));if(!stream.CanRead)throw new Exception("borrowed");
                var p=XmlSerializer.Deserialize<Model>("<Model/>",c)!;if(p.Id!=7||p.Zeta!=0||p.Name!="ctor"||c.GetTypeInfo(typeof(Model))!.Properties.Any(m=>m.IsRequired))throw new Exception("missing");
                int before=Explicit.Created;try{XmlSerializer.Deserialize<Explicit>("<Explicit/>",c);throw new Exception("missing required accepted");}catch(CoreXml.XmlProcessingException){}if(Explicit.Created!=before)throw new Exception("early creator");if(XmlSerializer.Deserialize<Explicit>("<Explicit><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Explicit>",c)!.Value!=null)throw new Exception("nil");if(XmlSerializer.Deserialize<TextModel>("<TextModel/>",c)!.Text!="")throw new Exception("text present");
                if(XmlSerializer.Deserialize<NonNullable>("<NonNullable><Value xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></NonNullable>",c)!.Value!=null)throw new Exception("nonnullable annotation not enforced");
            }return "ok";}}
            """;
        var(output,run)=Generate(code);run.Diagnostics.ShouldBeEmpty();var load=new AssemblyLoadContext("requiredHierarchy",true);try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));a.GetType("Consumer",true)!.GetMethod("Run")!.Invoke(null,null).ShouldBe("ok");}finally{load.Unload();}
    }

    [Test]
    public void Required_invalid_or_foreign_Sets_plans_keep_STXG002_and_healthy_contexts_without_obsolete_exceptions()
    {
        string[] cases={
            "public class Model(int id){public int Id{get;}=id;public required int Value=23;}",
            "public class Model{[SetsRequiredMembers]public Model(){Value=0;}public required int Value{get;set;}}",
            "public class Model{[SetsRequiredMembers]public Model(int id){Id=id;}public int Id{get;}public required int Value=0;}",
            "public class Model{[SetsRequiredMembers]public Model(int id){Id=id;Value=0;}public int Id{get;}[XmlIgnore]public required int Value{get;init;}}",
            "public class Model{[SetsRequiredMembers]public Model(int id){Id=id;Value=0;}public int Id{get;}public required int Value{private get;set;}}",
            "public class Model{[XmlConstructor,SetsRequiredMembers,Obsolete(\"user\",true)]public Model(int id){Id=id;Value=0;}public int Id{get;}public required int Value{get;init;}}",
            "public class Model{[SetsRequiredMembers]public Model(){Value=0;}[XmlConstructor]public Model(int id){Id=id;}public int Id{get;}public required int Value=23;}",
            "namespace System.Diagnostics.CodeAnalysis{public sealed class SetsRequiredMembersAttribute:Attribute{}}public class Model{[SetsRequiredMembers]public Model(int id){Id=id;Value=0;}public int Id{get;}public required int Value{get;init;}}",
            "namespace System.Runtime.CompilerServices{[AttributeUsage(AttributeTargets.All)]public sealed class RequiredMemberAttribute:Attribute{}}public class Model{[SetsRequiredMembers]public Model(int id){Id=id;Value=0;}public int Id{get;}public required int Value{get;init;}}"
        };
        foreach(string model in cases){var(_,run)=Generate("using System;using System.Diagnostics.CodeAnalysis;using CoreXml.Serialization;"+model+"[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}");run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));string text=run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString();text.ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);text.ShouldNotContain("partial class Broken",Shouldly.Case.Sensitive);}
        foreach(string model in new[]{
            "public class Model{[SetsRequiredMembers]public Model(int id){Id=id;Value=new();}public int Id{get;}public required System.Collections.Generic.List<int> Value{get;set;}}",
            "public class Child{[SetsRequiredMembers]public Child(int id){Id=id;Value=0;}public int Id{get;}public required int Value{get;init;}}public class Model{public Child? Child{get;set;}}",
            "public class B<T>{}public class Model:B<int>{[SetsRequiredMembers]public Model(int id){Id=id;Value=0;}public int Id{get;}public required int Value{get;init;}}"
        }){var(o,r)=Generate("using System;using System.Diagnostics.CodeAnalysis;using CoreXml.Serialization;"+model+"[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");r.Diagnostics.ShouldBeEmpty();Emit(o);}
    }

    [Test]
    public void Required_Sets_total_slots_imported_hierarchies_and_Core_binding_stay_bounded()
    {
        const string head="using System;using System.Diagnostics.CodeAnalysis;using CoreXml;using CoreXml.Serialization;";
        foreach(int count in new[]{32,33})
        {
            string model="public class Model{[SetsRequiredMembers]public Model(int id=7){Id=id;}public required int Id{get;init;}"+string.Concat(Enumerable.Range(1,count-1).Select(i=>"public required int P"+i+"{get;init;}=99;"))+"}";
            var component=CSharpCompilation.Create("Required"+count,[CSharpSyntaxTree.ParseText(head+model)],References,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));var runtime=new AssemblyLoadContext("requiredRuntime"+count,true);try{var a=runtime.LoadFromStream(new MemoryStream(Emit(component)));var type=a.GetType("Model",true)!;if(count==33)ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(()=>XmlSerializer.Deserialize("<Model/>",type));else{var p=XmlSerializer.Deserialize("<Model><P31>3</P31></Model>",type)!;type.GetProperty("P31")!.GetValue(p).ShouldBe(3);type.GetProperty("P1")!.GetValue(p).ShouldBe(0);}}finally{runtime.Unload();}
            var(output,run)=Generate(head+model+"[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");if(count==33){run.Diagnostics.ShouldNotBeEmpty();run.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();continue;}run.Diagnostics.ShouldBeEmpty();var load=new AssemblyLoadContext("requiredGen32",true);try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));var type=a.GetType("Model",true)!;var c=(XmlSerializerContext)Activator.CreateInstance(a.GetType("C",true)!)!;c.GetTypeInfo(type)!.ConstructorParameters.Count.ShouldBe(32);var p=XmlSerializer.Deserialize("<Model><P31>3</P31></Model>",type,c)!;type.GetProperty("P31")!.GetValue(p).ShouldBe(3);type.GetProperty("P1")!.GetValue(p).ShouldBe(0);}finally{load.Unload();}
        }
        const string hierarchy="public class B{protected B(int id){Id=id;}public required int Id{get;init;}}public class Model:B{[SetsRequiredMembers]public Model(int id):base(id){Value=0;}public required int Value{get;init;}}";var part=CSharpCompilation.Create("RequiredImportedHierarchy",[CSharpSyntaxTree.ParseText(head+hierarchy)],References,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));var refs=References.Append(MetadataReference.CreateFromImage(Emit(part)));var(_,pe)=Generate("using CoreXml.Serialization;[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}",refs);pe.Diagnostics.ShouldNotBeEmpty();pe.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));pe.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);
        var core=References.Single(r=> string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal));var alias=References.Where(r=>r!=core).Append(core.WithProperties(core.Properties.WithAliases(["xml"])));var(_,hidden)=Generate("extern alias xml;using System.Diagnostics.CodeAnalysis;public class Model{[SetsRequiredMembers]public Model(int id){Id=id;Value=0;}public int Id{get;}public required int Value{get;init;}}[xml::CoreXml.Serialization.XmlSerializable(typeof(Model))]public partial class C:xml::CoreXml.Serialization.XmlSerializerContext{}",alias);hidden.Diagnostics.ShouldNotBeEmpty();hidden.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));hidden.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }

    [Test]
    public void NoSets_original_negative_models_and_unselected_Sets_ctor_execute_both_modes_with_required_init_flags()
    {
        string[] models = {
            "public class Model(int id){public int Id{get;}=id;public required int Extra{get;init;}}",
            "public class Model(int id){public int Id{get;}=id;public required int Value{get;init;}}",
            "public class Model{[SetsRequiredMembers]public Model(){Value=0;}[XmlConstructor]public Model(int id){Id=id;}public int Id{get;}public required int Value{get;init;}}"
        };
        foreach (string model in models)
        {
            string member = model.Contains("Extra", StringComparison.Ordinal) ? "Extra" : "Value";
            var (output, run) = Generate("using System.Diagnostics.CodeAnalysis;using CoreXml.Serialization;" + model + "[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)][XmlSerializable(typeof(Model))]public partial class D:XmlSerializerContext{}");
            run.Diagnostics.ShouldBeEmpty(); run.Results.ShouldHaveSingleItem().GeneratedSources.Length.ShouldBe(2); var load = new AssemblyLoadContext("NoSetsOriginal" + member, true);
            try
            {
                var a = load.LoadFromStream(new MemoryStream(Emit(output))); var type = a.GetType("Model", true)!;
                foreach (string name in new[] { "C", "D" })
                {
                    var c = (XmlSerializerContext)Activator.CreateInstance(a.GetType(name, true)!)!; var info = c.GetTypeInfo(type)!; info.ConstructorParameters.Count.ShouldBe(2); info.Properties.Single(p => string.Equals(p.Name, member, StringComparison.Ordinal)).IsRequired.ShouldBeTrue(); info.Properties.Single(p => string.Equals(p.Name, "Id", StringComparison.Ordinal)).IsRequired.ShouldBeFalse(); info.ConstructorParameters.ShouldAllMatch(p => p.Set.ShouldBeNull());
                    ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => XmlSerializer.Deserialize("<Model/>", type, c)); var value = XmlSerializer.Deserialize("<Model><Id>3</Id><" + member + ">0</" + member + "></Model>", type, c)!; type.GetProperty("Id")!.GetValue(value).ShouldBe(3); type.GetProperty(member)!.GetValue(value).ShouldBe(0); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize("<Model/>", type));
                }
                var edges = a.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)).SelectMany(Edges).ToArray(); edges.Count(e => e.Op == OpCodes.Newobj && e.Target is ConstructorInfo c && c.DeclaringType == type && c.GetParameters().Length == 1).ShouldBe(4); edges.Count(e => e.Target == type.GetProperty(member)!.SetMethod).ShouldBe(4); edges.Any(e => e.Target == type.GetProperty("Id")!.SetMethod || e.Op == OpCodes.Newobj && e.Target is ConstructorInfo c && c.DeclaringType == type && c.GetParameters().Length == 0).ShouldBeFalse();
            }
            finally { load.Unload(); }
        }
    }

    [Test]
    public void NoSets_invalid_source_bound_set_field_hierarchy_identity_and_obsolete_plans_keep_healthy_siblings()
    {
        string[] models = {
            "public class Model(int value){public required int Value{get;init;}=value;}",
            "public class Model(int id){public int Id{get;}=id;public required int Value=23;}",
            "public class Model(int id){public int Id{get;}=id;public required int Value=0;}",
            "public class Model(int id){public int Id{get;}=id;[XmlIgnore]public required int Value{get;init;}}",
            "public class Model(int id){public int Id{get;}=id;public required int Value{private get;init;}}",
            "public class Model{public required int Value=23;}",
            "public class Model{[XmlConstructor]public Model(){}public Model(int id){Id=id;}public int Id{get;}public required int Value{get;init;}}",
            "public class B{}public class Model(int id):B{public int Id{get;}=id;public required int Value=23;}",
            "namespace System.Diagnostics.CodeAnalysis{public sealed class SetsRequiredMembersAttribute:Attribute{}}public class Model{[SetsRequiredMembers]public Model(int id){Id=id;}public int Id{get;}public required int Value{get;init;}}",
            "namespace System.Runtime.CompilerServices{[AttributeUsage(AttributeTargets.All)]public sealed class RequiredMemberAttribute:Attribute{}}public class Model(int id){public int Id{get;}=id;public required int Value{get;init;}}",
            "public class Model{[Obsolete(\"user error\",true)]public Model(int id){Id=id;}public int Id{get;}public required int Value{get;init;}}",
            "public class Model{[Obsolete(\"Constructors of types with required members are not supported in this version of your compiler.\",true)]public Model(int id){Id=id;}public int Id{get;}public required int Value{get;init;}}"
        };
        foreach (string model in models)
        {
            var (_, run) = Generate("using System;using System.Diagnostics.CodeAnalysis;using CoreXml.Serialization;" + model + "[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}");
            run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);
        }
        foreach (string model in new[] {
            "public class Model(int id){public int Id{get;}=id;public required System.Collections.Generic.List<int> Value{get;init;}}",
            "public class Model<T>(int id){public int Id{get;}=id;public required int Value{get;init;}}",
            "public class Child(int id){public int Id{get;}=id;public required int Value{get;init;}}public class Model{public Child? Child{get;set;}}",
            "public class Outer{public class Model(int id){public int Id{get;}=id;public required int Value{get;init;}}}"
        })
        {
            string type = model.Contains("Model<T>", StringComparison.Ordinal) ? "Model<int>" : model.Contains("class Outer", StringComparison.Ordinal) ? "Outer.Model" : "Model";
            var (o, r) = Generate("using System;using System.Diagnostics.CodeAnalysis;using CoreXml.Serialization;" + model + "[XmlSerializable(typeof(" + type + "))]public partial class C:XmlSerializerContext{}");
            r.Diagnostics.ShouldBeEmpty(); Emit(o);
        }
    }

    [Test]
    public void NoSets_imported_roots_reject_even_when_PE_filters_user_compatibility_obsolete_and_source_callers_reject()
    {
        const string message = "Constructors of types with required members are not supported in this version of your compiler.";
        foreach (bool obsolete in new[] { false, true })
        {
            string model = "using System;public class Model{" + (obsolete ? "[Obsolete(\"" + message + "\",true)]" : "") + "public Model(int id){Id=id;}public int Id{get;}public required int Value{get;init;}}";
            var component = CSharpCompilation.Create("NoSetsPE" + obsolete, [CSharpSyntaxTree.ParseText(model)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary, nullableContextOptions: NullableContextOptions.Enable)); byte[] image = Emit(component); var refs = References.Append(MetadataReference.CreateFromImage(image)).ToArray();
            var (_, run) = Generate("using CoreXml.Serialization;[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}", refs); run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);
            var imported = CSharpCompilation.Create("ImportedCall", [CSharpSyntaxTree.ParseText("public static class Caller{public static object Make()=>new Model(3){Value=0};}")], refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)); imported.GetTypeByMetadataName("Model")!.InstanceConstructors.Single().GetAttributes().ShouldBeEmpty(); byte[] caller = Emit(imported); var load = new AssemblyLoadContext("NoSetsPECall" + obsolete, true);
            try { var a = load.LoadFromStream(new MemoryStream(image)); var call = load.LoadFromStream(new MemoryStream(caller)); a.GetType("Model", true)!.GetProperty("Id")!.GetValue(call.GetType("Caller", true)!.GetMethod("Make")!.Invoke(null, null)).ShouldBe(3); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize("<Model/>", a.GetType("Model", true)!)); }
            finally { load.Unload(); }
            if (obsolete) { var source = component.AddSyntaxTrees(CSharpSyntaxTree.ParseText("public static class Caller{public static object Make()=>new Model(3){Value=0};}")); using var pe = new MemoryStream(); var result = source.Emit(pe); result.Success.ShouldBeFalse(); result.Diagnostics.Any(d => string.Equals(d.Id, "CS0619", StringComparison.Ordinal)).ShouldBeTrue(); }
        }
    }

    [Test]
    public void NoSets_thirty_two_slots_execute_thirty_three_reject_and_extern_only_Core_does_not_bind()
    {
        foreach (int count in new[] { 32, 33 })
        {
            string members = string.Concat(Enumerable.Range(1, count - 1).Select(i => "public required int P" + i + "{get;init;}=99;")); string model = "public class Model(int id=7){public int Id{get;}=id;" + members + "}";
            var (output, run) = Generate("using CoreXml.Serialization;" + model + "[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}");
            if (count == 33) { run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty(); continue; }
            run.Diagnostics.ShouldBeEmpty(); var load = new AssemblyLoadContext("NoSets32", true);
            try { var a = load.LoadFromStream(new MemoryStream(Emit(output))); var type = a.GetType("Model", true)!; var c = (XmlSerializerContext)Activator.CreateInstance(a.GetType("C", true)!)!; c.GetTypeInfo(type)!.ConstructorParameters.Count.ShouldBe(32); c.GetTypeInfo(type)!.Properties.Count(p => p.IsRequired).ShouldBe(31); ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => XmlSerializer.Deserialize("<Model/>", type, c)); string wire = "<Model>" + string.Concat(Enumerable.Range(1, 31).Select(i => "<P" + i + ">0</P" + i + ">")) + "</Model>"; var value = XmlSerializer.Deserialize(wire, type, c)!; type.GetProperty("Id")!.GetValue(value).ShouldBe(7); type.GetProperty("P31")!.GetValue(value).ShouldBe(0); }
            finally { load.Unload(); }
        }
        var core = References.Single(r => string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal)); var alias = References.Where(r => r != core).Append(core.WithProperties(core.Properties.WithAliases(["xml"]))); var (_, hidden) = Generate("extern alias xml;public class Model(int id){public int Id{get;}=id;public required int Value{get;init;}}[xml::CoreXml.Serialization.XmlSerializable(typeof(Model))]public partial class C:xml::CoreXml.Serialization.XmlSerializerContext{}", alias); hidden.Diagnostics.ShouldNotBeEmpty(); hidden.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); hidden.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }

    [Test]
    public void Required_hierarchy_original_negative_models_execute_both_modes_and_inherited_global_initializer_IL_is_real()
    {
        foreach (string model in new[] {
            "public class B(int id){public int Id{get;}=id;public required int Extra{get;init;}}public class Model(int id):B(id);",
            "public class B{}public class Model(int id):B{public int Id{get;}=id;public required int Value{get;init;}}"
        })
        {
            string member = model.Contains("Extra", StringComparison.Ordinal) ? "Extra" : "Value";
            var (output, run) = Generate("using CoreXml.Serialization;" + model + "[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)][XmlSerializable(typeof(Model))]public partial class D:XmlSerializerContext{}"); run.Diagnostics.ShouldBeEmpty(); var load = new AssemblyLoadContext("OriginalRequiredHierarchy" + member, true);
            try { var a = load.LoadFromStream(new MemoryStream(Emit(output))); var t = a.GetType("Model", true)!; foreach (string name in new[] { "C", "D" }) { var c = (XmlSerializerContext)Activator.CreateInstance(a.GetType(name, true)!)!; var info = c.GetTypeInfo(t)!; info.ConstructorParameters.Count.ShouldBe(2); info.Properties.Single(p => string.Equals(p.Name, member, StringComparison.Ordinal)).IsRequired.ShouldBeTrue(); info.ConstructorParameters.ShouldAllMatch(p => p.Set.ShouldBeNull()); ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => XmlSerializer.Deserialize("<Model/>", t, c)); var p = XmlSerializer.Deserialize("<Model><Id>3</Id><" + member + ">0</" + member + "></Model>", t, c)!; t.GetProperty("Id")!.GetValue(p).ShouldBe(3); t.GetProperty(member)!.GetValue(p).ShouldBe(0); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize("<Model/>", t)); } if (string.Equals(member, "Extra", StringComparison.Ordinal)) t.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute), false).ShouldBeFalse(); var edges = a.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)).SelectMany(Edges).ToArray(); edges.Count(e => e.Op == OpCodes.Newobj && e.Target is ConstructorInfo c && c.DeclaringType == t && c.GetParameters().Length == 1).ShouldBe(4); edges.Count(e => e.Target == t.GetProperty(member)!.DeclaringType!.GetProperty(member)!.SetMethod).ShouldBe(4); }
            finally { load.Unload(); }
        }
        const string code = """
            using System;using System.Linq;using System.Collections.Generic;using System.Diagnostics.CodeAnalysis;using CoreXml;using CoreXml.Serialization;
            public abstract class B{protected B(int id){Id=id;Trace.Add("base");}public int Id{get;}[XmlIgnore]public List<string> Trace{get;}=new();private int alpha=99;public required int Alpha{get=>alpha;init{Trace.Add("alpha");alpha=value;}}}
            public class M:B{protected M(int id):base(id){Trace.Add("middle");}[SetsRequiredMembers]protected M():base(-1){Alpha=23;}}
            public class Model:M,IXmlOnDeserializing,IXmlOnDeserialized{[SetsRequiredMembers]public Model():base(-1){Alpha=1;Zulu="zero";}[XmlConstructor]public Model(int id=7):base(id){Trace.Add("ctor");}private string? zulu="seed";public required string? Zulu{get=>zulu;init{Trace.Add("zulu");zulu=value;}}public void OnDeserializing()=>Trace.Add("before");public void OnDeserialized()=>Trace.Add("after");}
            [XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}
            [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)][XmlSerializable(typeof(Model))]public partial class D:XmlSerializerContext{}
            public static class Consumer{public static string Run(){foreach(XmlSerializerContext c in new XmlSerializerContext[]{new C(),new D()}){var info=c.GetTypeInfo(typeof(Model))!;if(info.ConstructorParameters.Count!=3||!info.ConstructorParameters.Select(p=>p.Name).SequenceEqual(new[]{"Id","Alpha","Zulu"})||info.Properties.Count(p=>p.IsRequired)!=2)throw new Exception("slots/actual selected NoSets presence");try{XmlSerializer.Deserialize<Model>("<Model/>",c);throw new Exception("missing accepted");}catch(CoreXml.XmlProcessingException){}var p=XmlSerializer.Deserialize<Model>("<Model><Zulu>x</Zulu><Alpha>0</Alpha></Model>",c)!;if(p.Id!=7||p.Alpha!=0||p.Zulu!="x"||!p.Trace.SequenceEqual(new[]{"base","middle","ctor","alpha","zulu","before","after"}))throw new Exception("global Ordinal not derived order/unselected root-base Sets");}return "ok";}}
            """;
        var (compiled, result) = Generate(code); result.Diagnostics.ShouldBeEmpty(); var context = new AssemblyLoadContext("HierarchyInitializerIL", true);
        try { var a = context.LoadFromStream(new MemoryStream(Emit(compiled))); a.GetType("Consumer", true)!.GetMethod("Run")!.Invoke(null, null).ShouldBe("ok"); var t = a.GetType("Model", true)!; var b = a.GetType("B", true)!; var edges = a.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)).SelectMany(Edges).ToArray(); edges.Count(e => e.Op == OpCodes.Newobj && e.Target is ConstructorInfo c && c.DeclaringType == t && c.GetParameters().Length == 1).ShouldBe(2); edges.Count(e => e.Target == b.GetProperty("Alpha")!.SetMethod).ShouldBe(2); edges.Count(e => e.Target == t.GetProperty("Zulu")!.SetMethod).ShouldBe(2); edges.Any(e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == b).ShouldBeFalse(); }
        finally { context.Unload(); }
    }

    [Test]
    public void Required_hierarchy_hiding_generic_nested_bound_field_setter_and_compiler_identity_cases_keep_healthy_siblings()
    {
        string[] cases = {
            "public class B(int id){public required int Id{get;init;}=id;}public class Model(int id):B(id);",
            "public class B(int id){public int Id{get;}=id;public required int Value=23;}public class Model(int id):B(id);",
            "public class B(int id){public int Id{get;}=id;public required int Value;}public class Model(int id):B(id);",
            "public class B(int id){public int Id{get;}=id;[XmlIgnore]public required int Value{get;init;}}public class Model(int id):B(id);",
            "public class B(int id){public int Id{get;}=id;public required int Value{private get;init;}}public class Model(int id):B(id);",
            "public class B{public required int Value{get;init;}}public class Model:B{}",
            "public class B(int id){public int Id{get;}=id;public virtual required int Value{get;init;}}public class Model(int id):B(id){public required override int Value{get;init;}}",
            "public class B(int id){public int Id{get;}=id;public int Shadow{get;set;}public required int Value{get;init;}}public class Model(int id):B(id){private new int Shadow=>0;}",
            "public class B(int id){public int Id{get;}=id;public int Shadow{get;set;}public required int Value{get;init;}}public class Model(int id):B(id){public static new int Shadow=>0;}",
            "public class B(int id){public int Id{get;}=id;public int Shadow{get;set;}public required int Value{get;init;}}public class Model(int id):B(id){[XmlIgnore]public new int Shadow=>0;}",
            "namespace System.Diagnostics.CodeAnalysis{public sealed class SetsRequiredMembersAttribute:Attribute{}}public class B{public required int Value{get;init;}}public class Model:B{[SetsRequiredMembers]public Model(int id){Id=id;}public int Id{get;}}",
            "namespace System.Runtime.CompilerServices{[AttributeUsage(AttributeTargets.All)]public sealed class RequiredMemberAttribute:Attribute{}}public class B{public required int Value{get;init;}}public class Model(int id):B{public int Id{get;}=id;}"
        };
        foreach (string model in cases) { var (_, run) = Generate("using System;using System.Diagnostics.CodeAnalysis;using CoreXml.Serialization;" + model + "[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}"); run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive); }
        foreach (string model in new[] {
            "public class B(int id){public int Id{get;}=id;public required System.Collections.Generic.List<int> Value{get;init;}}public class Model(int id):B(id);",
            "public class B<T>{public required int Value{get;init;}}public class Model(int id):B<int>{public int Id{get;}=id;}",
            "public class Outer{public class B{public required int Value{get;init;}}}public class Model(int id):Outer.B{public int Id{get;}=id;}",
            "public class B(int id){public int Id{get;}=id;public required int Value{get;init;}}public class Child(int id):B(id);public class Model{public Child? Child{get;set;}}"
        }) { var (o, r) = Generate("using System;using System.Diagnostics.CodeAnalysis;using CoreXml.Serialization;" + model + "[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}"); r.Diagnostics.ShouldBeEmpty(); Emit(o); }
    }

    [Test]
    public void Required_hierarchy_PE_base_and_root_stay_rejected_and_source_compiler_obligations_are_not_suppressed()
    {
        const string message = "Constructors of types with required members are not supported in this version of your compiler.";
        foreach (bool obsolete in new[] { false, true })
        {
            string b = "public abstract class B{" + (obsolete ? "[System.Obsolete(\"" + message + "\",true)]" : "") + "protected B(int id){Id=id;}public int Id{get;}public required int Value{get;init;}}"; const string model = "public class Model(int id):B(id);";
            var component = CSharpCompilation.Create("HierarchyBase" + obsolete, [CSharpSyntaxTree.ParseText(b)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)); byte[] baseImage = Emit(component); var refs = References.Append(MetadataReference.CreateFromImage(baseImage)).ToArray();
            var root = CSharpCompilation.Create("HierarchyRoot" + obsolete, [CSharpSyntaxTree.ParseText(model + "public static class Caller{public static object Make()=>new Model(3){Value=9};}")], refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)); byte[] image = Emit(root); root.GetTypeByMetadataName("B")!.InstanceConstructors.Single().GetAttributes().ShouldBeEmpty();
            foreach (bool imported in new[] { false, true }) { var (_, run) = Generate("using CoreXml.Serialization;" + (imported ? "" : model) + "[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}", imported ? refs.Append(MetadataReference.CreateFromImage(image)) : refs); run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive); }
            var load = new AssemblyLoadContext("PERequiredHierarchy" + obsolete, true); try { var ba = load.LoadFromStream(new MemoryStream(baseImage)); var a = load.LoadFromStream(new MemoryStream(image)); var type = a.GetType("Model", true)!; var value = a.GetType("Caller", true)!.GetMethod("Make")!.Invoke(null, null)!; type.GetProperty("Id")!.GetValue(value).ShouldBe(3); type.GetProperty("Value")!.GetValue(value).ShouldBe(9); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize("<Model/>", type)); if (obsolete) ba.GetType("B", true)!.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().GetCustomAttribute<ObsoleteAttribute>()!.IsError.ShouldBeTrue(); } finally { load.Unload(); }
            if (obsolete) { var source = CSharpCompilation.Create("AllSourceUserError", [CSharpSyntaxTree.ParseText(b + model)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)); using var pe = new MemoryStream(); var result = source.Emit(pe); result.Success.ShouldBeFalse(); result.Diagnostics.Any(d => string.Equals(d.Id, "CS0619", StringComparison.Ordinal)).ShouldBeTrue(); }
        }
        const string invalid = "using System.Diagnostics.CodeAnalysis;public class B{[SetsRequiredMembers]protected B(int id){}public required int Value{get;init;}}public class Model(int id):B(id);"; var chain = CSharpCompilation.Create("BadSetsChain", [CSharpSyntaxTree.ParseText(invalid)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)); using var stream = new MemoryStream(); var failed = chain.Emit(stream); failed.Success.ShouldBeFalse(); failed.Diagnostics.Any(d => string.Equals(d.Id, "CS9039", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void Required_hierarchy_total_slots_and_global_Core_binding_stay_bounded()
    {
        foreach (int count in new[] { 32, 33 })
        {
            string properties = string.Concat(Enumerable.Range(1, count - 1).Select(i => "public required int P" + i + "{get;init;}=99;")); string source = "using CoreXml.Serialization;public class B(int id){public int Id{get;}=id;" + properties + "}public class Model(int id=7):B(id);[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}"; var (output, run) = Generate(source);
            if (count == 33) { run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty(); continue; } run.Diagnostics.ShouldBeEmpty(); var load = new AssemblyLoadContext("RequiredHierarchy32", true);
            try { var a = load.LoadFromStream(new MemoryStream(Emit(output))); var type = a.GetType("Model", true)!; var c = (XmlSerializerContext)Activator.CreateInstance(a.GetType("C", true)!)!; c.GetTypeInfo(type)!.ConstructorParameters.Count.ShouldBe(32); c.GetTypeInfo(type)!.Properties.Count(p => p.IsRequired).ShouldBe(31); ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => XmlSerializer.Deserialize("<Model/>", type, c)); var value = XmlSerializer.Deserialize("<Model>" + string.Concat(Enumerable.Range(1, 31).Select(i => "<P" + i + ">0</P" + i + ">")) + "</Model>", type, c)!; type.GetProperty("Id")!.GetValue(value).ShouldBe(7); type.GetProperty("P31")!.GetValue(value).ShouldBe(0); } finally { load.Unload(); }
        }
        var core = References.Single(r => string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal)); var alias = References.Where(r => r != core).Append(core.WithProperties(core.Properties.WithAliases(["xml"]))); var (_, hidden) = Generate("extern alias xml;public class B{public required int Value{get;init;}}public class Model(int id):B{public int Id{get;}=id;}[xml::CoreXml.Serialization.XmlSerializable(typeof(Model))]public partial class C:xml::CoreXml.Serialization.XmlSerializerContext{}", alias); hidden.Diagnostics.ShouldNotBeEmpty(); hidden.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); hidden.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }

    [Test]
    public void Required_SET_seven_original_negatives_execute_both_modes_and_creator_IL_is_separate_from_Set_delegate_declarations()
    {
        foreach (string model in new[] {
            "public class B(int id){public int Id{get;}=id;public required int Extra{get;set;}}public class Model(int id):B(id);",
            "public class Model(int id){public int Id{get;}=id;public required int Extra{get;set;}}",
            "public class Model(int id){public int Id{get;}=id;public required int Value{get;set;}}",
            "public class Model{[SetsRequiredMembers]public Model(){Value=0;}[XmlConstructor]public Model(int id){Id=id;}public int Id{get;}public required int Value{get;set;}}",
            "public class Model(int id){public int Id{get;}=id;public required int Value{get;set;}}",
            "public class B{}public class Model(int id):B{public int Id{get;}=id;public required int Value{get;set;}}",
            "public class B(int id){public int Id{get;}=id;public required int Value{get;set;}}public class Model(int id):B(id);"
        })
        {
            string member = model.Contains("Extra", StringComparison.Ordinal) ? "Extra" : "Value";
            var (output, run) = Generate("using System.Diagnostics.CodeAnalysis;using CoreXml.Serialization;" + model + "[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)][XmlSerializable(typeof(Model))]public partial class D:XmlSerializerContext{}"); run.Diagnostics.ShouldBeEmpty(); var load = new AssemblyLoadContext("OriginalRequiredHierarchy" + member, true);
            try { var a = load.LoadFromStream(new MemoryStream(Emit(output))); var t = a.GetType("Model", true)!; foreach (string name in new[] { "C", "D" }) { var c = (XmlSerializerContext)Activator.CreateInstance(a.GetType(name, true)!)!; var info = c.GetTypeInfo(t)!; info.ConstructorParameters.Count.ShouldBe(2); info.Properties.Single(p => string.Equals(p.Name, member, StringComparison.Ordinal)).IsRequired.ShouldBeTrue(); info.ConstructorParameters[0].Set.ShouldBeNull(); info.ConstructorParameters[1].Set.ShouldNotBeNull(); ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => XmlSerializer.Deserialize("<Model/>", t, c)); var p = XmlSerializer.Deserialize("<Model><Id>3</Id><" + member + ">0</" + member + "></Model>", t, c)!; t.GetProperty("Id")!.GetValue(p).ShouldBe(3); t.GetProperty(member)!.GetValue(p).ShouldBe(0); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize("<Model/>", t)); } if (t.GetProperty(member)!.DeclaringType != t) t.IsDefined(typeof(System.Runtime.CompilerServices.RequiredMemberAttribute), false).ShouldBeFalse(); var creators = a.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)).Where(m => Edges(m).Any(e => e.Op == OpCodes.Newobj && e.Target is ConstructorInfo ctor && ctor.DeclaringType == t && ctor.GetParameters().Length == 1)).ToArray(); creators.Length.ShouldBe(4); var edges = creators.SelectMany(Edges).ToArray(); edges.Count(e => e.Op == OpCodes.Newobj && e.Target is ConstructorInfo c && c.DeclaringType == t && c.GetParameters().Length == 1).ShouldBe(4); edges.Count(e => e.Target == t.GetProperty(member)!.DeclaringType!.GetProperty(member)!.SetMethod).ShouldBe(4); }
            finally { load.Unload(); }
        }
        const string code = """
            using System;using System.Linq;using System.Collections.Generic;using System.Diagnostics.CodeAnalysis;using CoreXml;using CoreXml.Serialization;
            public abstract class B{protected B(int id){Id=id;Trace.Add("base");}public int Id{get;}[XmlIgnore]public List<string> Trace{get;}=new();private int alpha=99;public required int Alpha{get=>alpha;set{Trace.Add("alpha");alpha=value;}}}
            public class M:B{protected M(int id):base(id){Trace.Add("middle");}[SetsRequiredMembers]protected M():base(-1){Alpha=23;}}
            public class Model:M,IXmlOnDeserializing,IXmlOnDeserialized{[SetsRequiredMembers]public Model():base(-1){Alpha=1;Zulu="zero";}[XmlConstructor]public Model(int id=7):base(id){Trace.Add("ctor");}private string? zulu="seed";public required string? Zulu{get=>zulu;set{Trace.Add("zulu");zulu=value;}}public void OnDeserializing()=>Trace.Add("before");public void OnDeserialized()=>Trace.Add("after");}
            [XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}
            [XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata)][XmlSerializable(typeof(Model))]public partial class D:XmlSerializerContext{}
            public static class Consumer{public static string Run(){foreach(XmlSerializerContext c in new XmlSerializerContext[]{new C(),new D()}){var info=c.GetTypeInfo(typeof(Model))!;if(info.ConstructorParameters.Count!=3||!info.ConstructorParameters.Select(p=>p.Name).SequenceEqual(new[]{"Id","Alpha","Zulu"})||info.Properties.Count(p=>p.IsRequired)!=2)throw new Exception("slots/actual selected NoSets presence");try{XmlSerializer.Deserialize<Model>("<Model/>",c);throw new Exception("missing accepted");}catch(CoreXml.XmlProcessingException){}var p=XmlSerializer.Deserialize<Model>("<Model><Zulu>x</Zulu><Alpha>0</Alpha></Model>",c)!;if(p.Id!=7||p.Alpha!=0||p.Zulu!="x"||!p.Trace.SequenceEqual(new[]{"base","middle","ctor","alpha","zulu","before","after"}))throw new Exception("global Ordinal not derived order/unselected root-base Sets");}return "ok";}}
            """;
        var (compiled, result) = Generate(code); result.Diagnostics.ShouldBeEmpty(); var context = new AssemblyLoadContext("HierarchyInitializerIL", true);
        try { var a = context.LoadFromStream(new MemoryStream(Emit(compiled))); a.GetType("Consumer", true)!.GetMethod("Run")!.Invoke(null, null).ShouldBe("ok"); var t = a.GetType("Model", true)!; var b = a.GetType("B", true)!; var creators = a.GetTypes().SelectMany(t => t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly)).Where(m => Edges(m).Any(e => e.Op == OpCodes.Newobj && e.Target is ConstructorInfo ctor && ctor.DeclaringType == t && ctor.GetParameters().Length == 1)).ToArray(); creators.Length.ShouldBe(2); var edges = creators.SelectMany(Edges).ToArray(); edges.Count(e => e.Op == OpCodes.Newobj && e.Target is ConstructorInfo c && c.DeclaringType == t && c.GetParameters().Length == 1).ShouldBe(2); edges.Count(e => e.Target == b.GetProperty("Alpha")!.SetMethod).ShouldBe(2); edges.Count(e => e.Target == t.GetProperty("Zulu")!.SetMethod).ShouldBe(2); edges.Any(e => e.Op == OpCodes.Newobj && e.Target.DeclaringType == b).ShouldBeFalse(); }
        finally { context.Unload(); }
    }

    [Test]
    public void Required_SET_invalid_bound_field_private_hiding_and_compiler_identity_cases_keep_healthy_siblings()
    {
        string[] cases = {
            "public class B(int id){public required int Id{get;set;}=id;}public class Model(int id):B(id);",
            "public class B(int id){public int Id{get;}=id;public required int Value=23;}public class Model(int id):B(id);",
            "public class B(int id){public int Id{get;}=id;public required int Value;}public class Model(int id):B(id);",
            "public class B(int id){public int Id{get;}=id;[XmlIgnore]public required int Value{get;set;}}public class Model(int id):B(id);",
            "public class B(int id){public int Id{get;}=id;public required int Value{private get;init;}}public class Model(int id):B(id);",
            "public class B{public required int Value{get;set;}}public class Model:B{}",
            "public class B(int id){public int Id{get;}=id;public virtual required int Value{get;set;}}public class Model(int id):B(id){public required override int Value{get;set;}}",
            "public class B(int id){public int Id{get;}=id;public int Shadow{get;set;}public required int Value{get;set;}}public class Model(int id):B(id){private new int Shadow=>0;}",
            "public class B(int id){public int Id{get;}=id;public int Shadow{get;set;}public required int Value{get;set;}}public class Model(int id):B(id){public static new int Shadow=>0;}",
            "public class B(int id){public int Id{get;}=id;public int Shadow{get;set;}public required int Value{get;set;}}public class Model(int id):B(id){[XmlIgnore]public new int Shadow=>0;}",
            "namespace System.Diagnostics.CodeAnalysis{public sealed class SetsRequiredMembersAttribute:Attribute{}}public class B{public required int Value{get;set;}}public class Model:B{[SetsRequiredMembers]public Model(int id){Id=id;}public int Id{get;}}",
            "namespace System.Runtime.CompilerServices{[AttributeUsage(AttributeTargets.All)]public sealed class RequiredMemberAttribute:Attribute{}}public class B{public required int Value{get;set;}}public class Model(int id):B{public int Id{get;}=id;}",
            "public class Model{[Obsolete(\"owned error\",true)]public Model(int id){Id=id;}public int Id{get;}public required int Value{get;set;}}",
            "public class Model(int id){public int Id{get;}=id;[Obsolete(\"owned property\",true)]public required int Value{get;set;}}",
            "class B{public required int Value{get;set;}}public class Model(int id):B{public int Id{get;}=id;}"
        };
        foreach (string model in cases) { var (_, run) = Generate("using System;using System.Diagnostics.CodeAnalysis;using CoreXml.Serialization;" + model + "[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}"); run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive); }
        foreach (string model in new[] {
            "public class B(int id){public int Id{get;}=id;public required System.Collections.Generic.List<int> Value{get;set;}}public class Model(int id):B(id);",
            "public class B<T>{public required int Value{get;set;}}public class Model(int id):B<int>{public int Id{get;}=id;}",
            "public class Outer{public class B{public required int Value{get;set;}}}public class Model(int id):Outer.B{public int Id{get;}=id;}",
            "public class B(int id){public int Id{get;}=id;public required int Value{get;set;}}public class Child(int id):B(id);public class Model{public Child? Child{get;set;}}"
        }) { var (o, r) = Generate("using System;using System.Diagnostics.CodeAnalysis;using CoreXml.Serialization;" + model + "[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}"); r.Diagnostics.ShouldBeEmpty(); Emit(o); }
    }

    [Test]
    public void Required_SET_PE_roots_bases_user_obsolete_and_source_language_obligations_stay_rejected()
    {
        const string message = "Constructors of types with required members are not supported in this version of your compiler.";
        foreach (bool obsolete in new[] { false, true })
        {
            string b = "public abstract class B{" + (obsolete ? "[System.Obsolete(\"" + message + "\",true)]" : "") + "protected B(int id){Id=id;}public int Id{get;}public required int Value{get;set;}}"; const string model = "public class Model(int id):B(id);";
            var component = CSharpCompilation.Create("HierarchyBase" + obsolete, [CSharpSyntaxTree.ParseText(b)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)); byte[] baseImage = Emit(component); var refs = References.Append(MetadataReference.CreateFromImage(baseImage)).ToArray();
            var root = CSharpCompilation.Create("HierarchyRoot" + obsolete, [CSharpSyntaxTree.ParseText(model + "public static class Caller{public static object Make()=>new Model(3){Value=9};}")], refs, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)); byte[] image = Emit(root); root.GetTypeByMetadataName("B")!.InstanceConstructors.Single().GetAttributes().ShouldBeEmpty();
            foreach (bool imported in new[] { false, true }) { var (_, run) = Generate("using CoreXml.Serialization;" + (imported ? "" : model) + "[XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}", imported ? refs.Append(MetadataReference.CreateFromImage(image)) : refs); run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive); }
            var load = new AssemblyLoadContext("PERequiredHierarchy" + obsolete, true); try { var ba = load.LoadFromStream(new MemoryStream(baseImage)); var a = load.LoadFromStream(new MemoryStream(image)); var type = a.GetType("Model", true)!; var value = a.GetType("Caller", true)!.GetMethod("Make")!.Invoke(null, null)!; type.GetProperty("Id")!.GetValue(value).ShouldBe(3); type.GetProperty("Value")!.GetValue(value).ShouldBe(9); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlSerializer.Deserialize("<Model/>", type)); if (obsolete) ba.GetType("B", true)!.GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single().GetCustomAttribute<ObsoleteAttribute>()!.IsError.ShouldBeTrue(); } finally { load.Unload(); }
            if (obsolete) { var source = CSharpCompilation.Create("AllSourceUserError", [CSharpSyntaxTree.ParseText(b + model)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)); using var pe = new MemoryStream(); var result = source.Emit(pe); result.Success.ShouldBeFalse(); result.Diagnostics.Any(d => string.Equals(d.Id, "CS0619", StringComparison.Ordinal)).ShouldBeTrue(); }
        }
        var flat = CSharpCompilation.Create("FlatRequiredSET", [CSharpSyntaxTree.ParseText("public class Flat(int id){public int Id{get;}=id;public required int Value{get;set;}}")], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)); var flatRefs = References.Append(MetadataReference.CreateFromImage(Emit(flat))); var (_, flatRun) = Generate("using CoreXml.Serialization;[XmlSerializable(typeof(Flat))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}", flatRefs); flatRun.Diagnostics.ShouldNotBeEmpty(); flatRun.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); flatRun.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);
        const string invalid = "using System.Diagnostics.CodeAnalysis;public class B{[SetsRequiredMembers]protected B(int id){}public required int Value{get;set;}}public class Model(int id):B(id);"; var chain = CSharpCompilation.Create("BadSetsChain", [CSharpSyntaxTree.ParseText(invalid)], References, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)); using var stream = new MemoryStream(); var failed = chain.Emit(stream); failed.Success.ShouldBeFalse(); failed.Diagnostics.Any(d => string.Equals(d.Id, "CS9039", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void Required_SET_total_slots_and_global_Core_binding_stay_bounded()
    {
        foreach (int count in new[] { 32, 33 })
        {
            string properties = string.Concat(Enumerable.Range(1, count - 1).Select(i => "public required int P" + i + "{get;set;}=99;")); string source = "using CoreXml.Serialization;public class B(int id){public int Id{get;}=id;" + properties + "}public class Model(int id=7):B(id);[XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}"; var (output, run) = Generate(source);
            if (count == 33) { run.Diagnostics.ShouldNotBeEmpty(); run.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); run.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty(); continue; } run.Diagnostics.ShouldBeEmpty(); var load = new AssemblyLoadContext("RequiredHierarchy32", true);
            try { var a = load.LoadFromStream(new MemoryStream(Emit(output))); var type = a.GetType("Model", true)!; var c = (XmlSerializerContext)Activator.CreateInstance(a.GetType("C", true)!)!; c.GetTypeInfo(type)!.ConstructorParameters.Count.ShouldBe(32); c.GetTypeInfo(type)!.Properties.Count(p => p.IsRequired).ShouldBe(31); ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(() => XmlSerializer.Deserialize("<Model/>", type, c)); var value = XmlSerializer.Deserialize("<Model>" + string.Concat(Enumerable.Range(1, 31).Select(i => "<P" + i + ">0</P" + i + ">")) + "</Model>", type, c)!; type.GetProperty("Id")!.GetValue(value).ShouldBe(7); type.GetProperty("P31")!.GetValue(value).ShouldBe(0); } finally { load.Unload(); }
        }
        var core = References.Single(r => string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal)); var alias = References.Where(r => r != core).Append(core.WithProperties(core.Properties.WithAliases(["xml"]))); var (_, hidden) = Generate("extern alias xml;public class B{public required int Value{get;set;}}public class Model(int id):B{public int Id{get;}=id;}[xml::CoreXml.Serialization.XmlSerializable(typeof(Model))]public partial class C:xml::CoreXml.Serialization.XmlSerializerContext{}", alias); hidden.Diagnostics.ShouldNotBeEmpty(); hidden.Diagnostics.ShouldAllMatch(d => d.Id.ShouldBe("CXMLG002")); hidden.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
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
