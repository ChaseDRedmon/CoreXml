using System.Reflection;
using System.Reflection.Emit;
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

public sealed class NullableAnnotationGenerationTests
{
    private static readonly System.Collections.Immutable.ImmutableArray<MetadataReference> References = CoreXml.TestSupport.RoslynTestReferences.Full;
    private static CSharpCompilation Compile(string name,string source,IEnumerable<MetadataReference>? references=null)=>CSharpCompilation.Create(name,[CSharpSyntaxTree.ParseText(source,new CSharpParseOptions(LanguageVersion.Latest))],references??References,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,nullableContextOptions:NullableContextOptions.Enable));
    private static (Compilation Output,GeneratorDriverRunResult Run) Generate(string source,IEnumerable<MetadataReference>? references=null){var input=Compile("NullableAnnotationProbe",source,references);GeneratorDriver driver=CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()],parseOptions:new CSharpParseOptions(LanguageVersion.Latest));driver=driver.RunGeneratorsAndUpdateCompilation(input,out var output,out _);return(output,driver.GetRunResult());}
    private static byte[] Emit(Compilation output){using var pe=new MemoryStream();var result=output.Emit(pe);result.Success.ShouldBeTrue(string.Join("\n",result.Diagnostics));result.Diagnostics.Any(d=>d.Severity>=DiagnosticSeverity.Warning).ShouldBeFalse();return pe.ToArray();}
    private const string Header="using System;using System.Linq;using System.Diagnostics.CodeAnalysis;using CoreXml;using CoreXml.Serialization;";
    private const string Contexts="[XmlSourceGenerationOptions(RespectNullableAnnotations=true)][XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata,RespectNullableAnnotations=true)][XmlSerializable(typeof(Model))]public partial class D:XmlSerializerContext{}";
    [Test]
    public void Effective_source_and_PE_property_accessor_and_contradictory_flow_facts_match_NIC_and_bind_genuine_eleven_argument_IL()
    {
        string[] names=["Plain","Nullable","Allow","Disallow","Maybe","Not","Both"];
        string[] attrs=["","","[AllowNull]","[DisallowNull]","[MaybeNull]","[NotNull]","[AllowNull,DisallowNull,MaybeNull,NotNull]"];
        string props=string.Concat(names.Select((name,i)=>"private string? _"+name+";"+attrs[i]+"public string"+(i is 1 or 3 or 5 or 6?"?":"")+" "+name+"{get=>_"+name+"!;set=>_"+name+"=value;}"));
        string model="public class Model{"+props+"private string? value;public string Accessor{[return:MaybeNull]get=>value!;[param:AllowNull]set=>this.value=value;}private int? count;[DisallowNull]public int? Count{get=>count;set=>count=value;}}";
        byte[] image=Emit(Compile("NullableComponent",Header+model));
        foreach(bool imported in new[]{false,true})
        {
            var(output,run)=Generate(Header+(imported?"":model)+Contexts,imported?References.Append(MetadataReference.CreateFromImage(image)):References);run.Diagnostics.ShouldBeEmpty();var load=new AssemblyLoadContext("nullable-flows"+imported,true);
            try{var plain=imported?load.LoadFromStream(new MemoryStream(image)):null;var a=load.LoadFromStream(new MemoryStream(Emit(output)));var type=(plain??a).GetType("Model",true)!;var nic=new NullabilityInfoContext();foreach(string cn in new[]{"C","D"}){var c=(XmlSerializerContext)Activator.CreateInstance(a.GetType(cn,true)!)!;var info=c.GetTypeInfo(type)!;foreach(var p in info.Properties){var clr=type.GetProperty(p.Name)!;bool canNull=!clr.PropertyType.IsValueType||Nullable.GetUnderlyingType(clr.PropertyType)!=null;p.IsGetNullable.ShouldBe(canNull&&nic.Create(clr).ReadState!=NullabilityState.NotNull);p.IsSetNullable.ShouldBe(canNull&&nic.Create(clr).WriteState!=NullabilityState.NotNull);string xml="<Model><"+p.Name+" xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>";if(p.IsSetNullable)XmlSerializer.Deserialize(xml,type,c).ShouldNotBeNull();else ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(()=>XmlSerializer.Deserialize(xml,type,c));}var sourceAllow=info.Properties.Single(p=> string.Equals(p.Name, "Allow", StringComparison.Ordinal));sourceAllow.IsSetNullable.ShouldBeTrue();info.Properties.Single(p=> string.Equals(p.Name, "Accessor", StringComparison.Ordinal)).IsGetNullable.ShouldBeTrue();info.Properties.Single(p=> string.Equals(p.Name, "Both", StringComparison.Ordinal)).IsSetNullable.ShouldBeFalse();}
                var constructors=a.GetTypes().SelectMany(t=>t.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly)).SelectMany(Edges).Where(e=>e.Op==OpCodes.Newobj&&e.Target is ConstructorInfo ci&&ci.DeclaringType==typeof(XmlPropertyInfo)).Select(e=>(ConstructorInfo)e.Target).ToArray();constructors.Length.ShouldBe(18);constructors.ShouldAllMatch(ci=>ci.GetParameters().Length.ShouldBe(11));
            }finally{load.Unload();}
        }
    }
    [Test]
    public void Actual_selected_parameter_incoming_annotations_override_getter_but_initializer_suffix_uses_member_facts()
    {
        foreach(bool allow in new[]{false,true})
        {
            // An explicit marker selects the argument constructor over the otherwise preferred public zero constructor.
            string model="public static class P{public static int Created;}public class Model{[XmlConstructor]public Model("+(allow?"[AllowNull]string name":"[DisallowNull]string? name")+"){P.Created++;Name=name!;}public Model(){P.Created++;}public string"+(allow?"":"?")+" Name{get;}=null!;public string Init{get;init;}=\"seed\";}";
            var(output,run)=Generate(Header+model+Contexts);run.Diagnostics.ShouldBeEmpty();var load=new AssemblyLoadContext("nullable-prefix"+allow,true);
            try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));var type=a.GetType("Model",true)!;var created=a.GetType("P",true)!.GetField("Created")!;foreach(string cn in new[]{"C","D"}){var c=(XmlSerializerContext)Activator.CreateInstance(a.GetType(cn,true)!)!;var info=c.GetTypeInfo(type)!;info.ConstructorParameters.Count.ShouldBe(2);var name=info.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal));name.IsGetNullable.ShouldBe(!allow);name.IsSetNullable.ShouldBe(allow);info.Properties.Single(p=> string.Equals(p.Name, "Init", StringComparison.Ordinal)).IsSetNullable.ShouldBeFalse();int before=(int)created.GetValue(null)!;string nil="<Model><Name xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>";if(allow)type.GetProperty("Name")!.GetValue(XmlSerializer.Deserialize(nil,type,c)).ShouldBeNull();else{ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(()=>XmlSerializer.Deserialize(nil,type,c));created.GetValue(null).ShouldBe(before);}type.GetProperty("Init")!.GetValue(XmlSerializer.Deserialize("<Model/>",type,c)).ShouldBeNull();ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(()=>XmlSerializer.Deserialize("<Model><Init xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>",type,c));var rf=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;rf.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsSetNullable.ShouldBe(allow);}}
            finally{load.Unload();}
        }
    }
    [Test]
    public void Nullable_boolean_setting_validates_constants_keeps_healthy_siblings_and_actual_options_override_attributed_defaults()
    {
        const string model="public class Model{public string Name{get;set;}=null!;}";var(_,invalid)=Generate(Header+model+"[XmlSourceGenerationOptions(RespectNullableAnnotations=123)][XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}");invalid.Diagnostics.ShouldNotBeEmpty();invalid.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG005"));invalid.Results.ShouldHaveSingleItem().GeneratedSources.ShouldHaveSingleItem().SourceText.ToString().ShouldContain("partial class Healthy",Shouldly.Case.Sensitive);
        var(output,run)=Generate(Header+model+Contexts+"[XmlSourceGenerationOptions(RespectNullableAnnotations=false)][XmlSerializable(typeof(Model))]public partial class F:XmlSerializerContext{}");run.Diagnostics.ShouldBeEmpty();var load=new AssemblyLoadContext("nullable-settings",true);
        try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));var type=a.GetType("Model",true)!;foreach(string cn in new[]{"C","D","F"}){var ct=a.GetType(cn,true)!;var c=(XmlSerializerContext)Activator.CreateInstance(ct)!;c.Options.RespectNullableAnnotations.ShouldBe(!string.Equals(cn, "F", StringComparison.Ordinal));foreach(bool flag in new[]{false,true}){var options=new XmlSerializerOptions{RespectNullableAnnotations=flag};var supplied=(XmlSerializerContext)Activator.CreateInstance(ct,options)!;supplied.Options.ShouldBeSameAs(options);options.IsReadOnly.ShouldBeTrue();supplied.Options.RespectNullableAnnotations.ShouldBe(flag);supplied.GetTypeInfo(type)!.Properties.ShouldHaveSingleItem().IsSetNullable.ShouldBeFalse();}}}finally{load.Unload();}
        var core=References.Single(r=> string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal));var aliases=References.Where(r=>r!=core).Append(core.WithProperties(core.Properties.WithAliases(["xml"])));var(_,ordinary)=Generate("extern alias xml;"+model+"[xml::CoreXml.Serialization.XmlSourceGenerationOptions(RespectNullableAnnotations=true)][xml::CoreXml.Serialization.XmlSerializable(typeof(Model))]public partial class C:xml::CoreXml.Serialization.XmlSerializerContext{}",aliases);ordinary.Diagnostics.ShouldNotBeEmpty();ordinary.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));ordinary.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
        var(_,hidden)=Generate("extern alias xml;public class Model(string name){public string Name{get;}=name;}[xml::CoreXml.Serialization.XmlSourceGenerationOptions(RespectNullableAnnotations=true)][xml::CoreXml.Serialization.XmlSerializable(typeof(Model))]public partial class C:xml::CoreXml.Serialization.XmlSerializerContext{}",aliases);hidden.Diagnostics.ShouldNotBeEmpty();hidden.Diagnostics.ShouldAllMatch(d=>d.Id.ShouldBe("CXMLG002"));hidden.Results.ShouldHaveSingleItem().GeneratedSources.ShouldBeEmpty();
    }
    [Test]
    public void Closed_generic_declaring_annotations_are_enforced_while_outer_collection_members_not_elements_or_root_null_are_checked()
    {
        const string source="public class B<T>{[DisallowNull]public T? Data{get;set;}}public class Model:B<string>{public System.Collections.Generic.List<string> Items{get;set;}=new();}";var(output,run)=Generate(Header+source+Contexts);run.Diagnostics.ShouldBeEmpty();var load=new AssemblyLoadContext("nullable-generic",true);
        try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));var type=a.GetType("Model",true)!;foreach(string cn in new[]{"C","D"}){var c=(XmlSerializerContext)Activator.CreateInstance(a.GetType(cn,true)!)!;var i=c.GetTypeInfo(type)!;var p=i.Properties.Single(p=> string.Equals(p.Name, "Data", StringComparison.Ordinal));p.IsGetNullable.ShouldBeTrue();p.IsSetNullable.ShouldBeFalse();i.Properties.Single(p=> string.Equals(p.Name, "Items", StringComparison.Ordinal)).IsSetNullable.ShouldBeFalse();ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(()=>XmlSerializer.Deserialize("<Model><Data xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>",type,c));ShouldlyTestExtensions.ShouldThrowExact<CoreXml.XmlProcessingException>(()=>XmlSerializer.Deserialize("<Model><Items xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>",type,c));var value=XmlSerializer.Deserialize("<Model><Items><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Items></Model>",type,c)!;((IEnumerable<string?>)type.GetProperty("Items")!.GetValue(value)!).ShouldHaveSingleItem().ShouldBeNull();XmlSerializer.Deserialize("<Model xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>",type,c).ShouldBeNull();}var rf=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;var rfp=rf.Properties.Single(p=> string.Equals(p.Name, "Data", StringComparison.Ordinal));rfp.IsGetNullable.ShouldBeTrue();rfp.IsSetNullable.ShouldBeFalse();}finally{load.Unload();}
    }
    private static IEnumerable<(OpCode Op,MethodBase Target)> Edges(MethodInfo method)
    {
        var bytes=method.GetMethodBody()?.GetILAsByteArray();if(bytes is null)yield break;var codes=typeof(OpCodes).GetFields(BindingFlags.Public|BindingFlags.Static).Where(f=>f.FieldType==typeof(OpCode)).Select(f=>(OpCode)f.GetValue(null)!).ToDictionary(o=>o.Value);for(int i=0;i<bytes.Length;){short value=bytes[i++]==0xfe?unchecked((short)(0xfe00|bytes[i++])):bytes[i-1];var op=codes[value];if(op.OperandType==OperandType.InlineMethod)yield return(op,method.Module.ResolveMethod(BitConverter.ToInt32(bytes,i),method.DeclaringType?.GetGenericArguments(),method.GetGenericArguments())!);i+=op.OperandType switch{OperandType.InlineNone=>0,OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar=>1,OperandType.InlineVar=>2,OperandType.InlineI8 or OperandType.InlineR=>8,OperandType.InlineSwitch=>4+4*BitConverter.ToInt32(bytes,i),_=>4};}
    }
}
