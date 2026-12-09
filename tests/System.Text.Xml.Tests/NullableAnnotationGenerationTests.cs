using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Loader;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using System.Text.Xml.SourceGeneration;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class NullableAnnotationGenerationTests
{
    private static readonly MetadataReference[] References=((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")!).Split(Path.PathSeparator).Where(p=> !string.Equals(p, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal)).Select(p=>MetadataReference.CreateFromFile(p)).Append(MetadataReference.CreateFromFile(typeof(XmlSerializerContext).Assembly.Location)).ToArray();
    private static CSharpCompilation Compile(string name,string source,IEnumerable<MetadataReference>? references=null)=>CSharpCompilation.Create(name,[CSharpSyntaxTree.ParseText(source,new CSharpParseOptions(LanguageVersion.Latest))],references??References,new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary,nullableContextOptions:NullableContextOptions.Enable));
    private static (Compilation Output,GeneratorDriverRunResult Run) Generate(string source,IEnumerable<MetadataReference>? references=null){var input=Compile("NullableAnnotationProbe",source,references);GeneratorDriver driver=CSharpGeneratorDriver.Create([new XmlSerializerGenerator().AsSourceGenerator()],parseOptions:new CSharpParseOptions(LanguageVersion.Latest));driver=driver.RunGeneratorsAndUpdateCompilation(input,out var output,out _);return(output,driver.GetRunResult());}
    private static byte[] Emit(Compilation output){using var pe=new MemoryStream();var result=output.Emit(pe);Assert.True(result.Success,string.Join("\n",result.Diagnostics));Assert.DoesNotContain(result.Diagnostics,d=>d.Severity>=DiagnosticSeverity.Warning);return pe.ToArray();}
    private const string Header="using System;using System.Linq;using System.Diagnostics.CodeAnalysis;using System.Text.Xml;using System.Text.Xml.Serialization;";
    private const string Contexts="[XmlSourceGenerationOptions(RespectNullableAnnotations=true)][XmlSerializable(typeof(Model))]public partial class C:XmlSerializerContext{}[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata,RespectNullableAnnotations=true)][XmlSerializable(typeof(Model))]public partial class D:XmlSerializerContext{}";
    [Fact]
    public void Effective_source_and_PE_property_accessor_and_contradictory_flow_facts_match_NIC_and_bind_genuine_eleven_argument_IL()
    {
        string[] names=["Plain","Nullable","Allow","Disallow","Maybe","Not","Both"];
        string[] attrs=["","","[AllowNull]","[DisallowNull]","[MaybeNull]","[NotNull]","[AllowNull,DisallowNull,MaybeNull,NotNull]"];
        string props=string.Concat(names.Select((name,i)=>"private string? _"+name+";"+attrs[i]+"public string"+(i is 1 or 3 or 5 or 6?"?":"")+" "+name+"{get=>_"+name+"!;set=>_"+name+"=value;}"));
        string model="public class Model{"+props+"private string? value;public string Accessor{[return:MaybeNull]get=>value!;[param:AllowNull]set=>this.value=value;}private int? count;[DisallowNull]public int? Count{get=>count;set=>count=value;}}";
        byte[] image=Emit(Compile("NullableComponent",Header+model));
        foreach(bool imported in new[]{false,true})
        {
            var(output,run)=Generate(Header+(imported?"":model)+Contexts,imported?References.Append(MetadataReference.CreateFromImage(image)):References);Assert.Empty(run.Diagnostics);var load=new AssemblyLoadContext("nullable-flows"+imported,true);
            try{var plain=imported?load.LoadFromStream(new MemoryStream(image)):null;var a=load.LoadFromStream(new MemoryStream(Emit(output)));var type=(plain??a).GetType("Model",true)!;var nic=new NullabilityInfoContext();foreach(string cn in new[]{"C","D"}){var c=(XmlSerializerContext)Activator.CreateInstance(a.GetType(cn,true)!)!;var info=c.GetTypeInfo(type)!;foreach(var p in info.Properties){var clr=type.GetProperty(p.Name)!;bool canNull=!clr.PropertyType.IsValueType||Nullable.GetUnderlyingType(clr.PropertyType)!=null;Assert.Equal(canNull&&nic.Create(clr).ReadState!=NullabilityState.NotNull,p.IsGetNullable);Assert.Equal(canNull&&nic.Create(clr).WriteState!=NullabilityState.NotNull,p.IsSetNullable);string xml="<Model><"+p.Name+" xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>";if(p.IsSetNullable)Assert.NotNull(XmlSerializer.Deserialize(xml,type,c));else Assert.Throws<System.Text.Xml.XmlProcessingException>(()=>XmlSerializer.Deserialize(xml,type,c));}var sourceAllow=info.Properties.Single(p=> string.Equals(p.Name, "Allow", StringComparison.Ordinal));Assert.True(sourceAllow.IsSetNullable);Assert.True(info.Properties.Single(p=> string.Equals(p.Name, "Accessor", StringComparison.Ordinal)).IsGetNullable);Assert.False(info.Properties.Single(p=> string.Equals(p.Name, "Both", StringComparison.Ordinal)).IsSetNullable);}
                var constructors=a.GetTypes().SelectMany(t=>t.GetMethods(BindingFlags.Public|BindingFlags.NonPublic|BindingFlags.Instance|BindingFlags.Static|BindingFlags.DeclaredOnly)).SelectMany(Edges).Where(e=>e.Op==OpCodes.Newobj&&e.Target is ConstructorInfo ci&&ci.DeclaringType==typeof(XmlPropertyInfo)).Select(e=>(ConstructorInfo)e.Target).ToArray();Assert.Equal(18,constructors.Length);Assert.All(constructors,ci=>Assert.Equal(11,ci.GetParameters().Length));
            }finally{load.Unload();}
        }
    }
    [Fact]
    public void Actual_selected_parameter_incoming_annotations_override_getter_but_initializer_suffix_uses_member_facts()
    {
        foreach(bool allow in new[]{false,true})
        {
            // An explicit marker selects the argument constructor over the otherwise preferred public zero constructor.
            string model="public static class P{public static int Created;}public class Model{[XmlConstructor]public Model("+(allow?"[AllowNull]string name":"[DisallowNull]string? name")+"){P.Created++;Name=name!;}public Model(){P.Created++;}public string"+(allow?"":"?")+" Name{get;}=null!;public string Init{get;init;}=\"seed\";}";
            var(output,run)=Generate(Header+model+Contexts);Assert.Empty(run.Diagnostics);var load=new AssemblyLoadContext("nullable-prefix"+allow,true);
            try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));var type=a.GetType("Model",true)!;var created=a.GetType("P",true)!.GetField("Created")!;foreach(string cn in new[]{"C","D"}){var c=(XmlSerializerContext)Activator.CreateInstance(a.GetType(cn,true)!)!;var info=c.GetTypeInfo(type)!;Assert.Equal(2,info.ConstructorParameters.Count);var name=info.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal));Assert.Equal(!allow,name.IsGetNullable);Assert.Equal(allow,name.IsSetNullable);Assert.False(info.Properties.Single(p=> string.Equals(p.Name, "Init", StringComparison.Ordinal)).IsSetNullable);int before=(int)created.GetValue(null)!;string nil="<Model><Name xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>";if(allow)Assert.Null(type.GetProperty("Name")!.GetValue(XmlSerializer.Deserialize(nil,type,c)));else{Assert.Throws<System.Text.Xml.XmlProcessingException>(()=>XmlSerializer.Deserialize(nil,type,c));Assert.Equal(before,created.GetValue(null));}Assert.Null(type.GetProperty("Init")!.GetValue(XmlSerializer.Deserialize("<Model/>",type,c)));Assert.Throws<System.Text.Xml.XmlProcessingException>(()=>XmlSerializer.Deserialize("<Model><Init xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>",type,c));var rf=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;Assert.Equal(allow,rf.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsSetNullable);}}
            finally{load.Unload();}
        }
    }
    [Fact]
    public void Nullable_boolean_setting_validates_constants_keeps_healthy_siblings_and_actual_options_override_attributed_defaults()
    {
        const string model="public class Model{public string Name{get;set;}=null!;}";var(_,invalid)=Generate(Header+model+"[XmlSourceGenerationOptions(RespectNullableAnnotations=123)][XmlSerializable(typeof(Model))]public partial class Broken:XmlSerializerContext{}public class Good{}[XmlSerializable(typeof(Good))]public partial class Healthy:XmlSerializerContext{}");Assert.NotEmpty(invalid.Diagnostics);Assert.All(invalid.Diagnostics,d=>Assert.Equal("STXG005",d.Id));Assert.Contains("partial class Healthy",Assert.Single(Assert.Single(invalid.Results).GeneratedSources).SourceText.ToString());
        var(output,run)=Generate(Header+model+Contexts+"[XmlSourceGenerationOptions(RespectNullableAnnotations=false)][XmlSerializable(typeof(Model))]public partial class F:XmlSerializerContext{}");Assert.Empty(run.Diagnostics);var load=new AssemblyLoadContext("nullable-settings",true);
        try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));var type=a.GetType("Model",true)!;foreach(string cn in new[]{"C","D","F"}){var ct=a.GetType(cn,true)!;var c=(XmlSerializerContext)Activator.CreateInstance(ct)!;Assert.Equal(!string.Equals(cn, "F", StringComparison.Ordinal), c.Options.RespectNullableAnnotations);foreach(bool flag in new[]{false,true}){var options=new XmlSerializerOptions{RespectNullableAnnotations=flag};var supplied=(XmlSerializerContext)Activator.CreateInstance(ct,options)!;Assert.Same(options,supplied.Options);Assert.True(options.IsReadOnly);Assert.Equal(flag,supplied.Options.RespectNullableAnnotations);Assert.False(Assert.Single(supplied.GetTypeInfo(type)!.Properties).IsSetNullable);}}}finally{load.Unload();}
        var core=References.Single(r=> string.Equals(r.Display, typeof(XmlSerializerContext).Assembly.Location, StringComparison.Ordinal));var aliases=References.Where(r=>r!=core).Append(core.WithProperties(core.Properties.WithAliases(["xml"])));var(_,ordinary)=Generate("extern alias xml;"+model+"[xml::System.Text.Xml.Serialization.XmlSourceGenerationOptions(RespectNullableAnnotations=true)][xml::System.Text.Xml.Serialization.XmlSerializable(typeof(Model))]public partial class C:xml::System.Text.Xml.Serialization.XmlSerializerContext{}",aliases);Assert.NotEmpty(ordinary.Diagnostics);Assert.All(ordinary.Diagnostics,d=>Assert.Equal("STXG002",d.Id));Assert.Empty(Assert.Single(ordinary.Results).GeneratedSources);
        var(_,hidden)=Generate("extern alias xml;public class Model(string name){public string Name{get;}=name;}[xml::System.Text.Xml.Serialization.XmlSourceGenerationOptions(RespectNullableAnnotations=true)][xml::System.Text.Xml.Serialization.XmlSerializable(typeof(Model))]public partial class C:xml::System.Text.Xml.Serialization.XmlSerializerContext{}",aliases);Assert.NotEmpty(hidden.Diagnostics);Assert.All(hidden.Diagnostics,d=>Assert.Equal("STXG002",d.Id));Assert.Empty(Assert.Single(hidden.Results).GeneratedSources);
    }
    [Fact]
    public void Generic_declaring_annotations_remain_type_permissive_while_outer_collection_members_not_elements_or_root_null_are_checked()
    {
        const string source="public class B<T>{[DisallowNull]public T? Data{get;set;}}public class Model:B<string>{public System.Collections.Generic.List<string> Items{get;set;}=new();}";var(output,run)=Generate(Header+source+Contexts);Assert.Empty(run.Diagnostics);var load=new AssemblyLoadContext("nullable-generic",true);
        try{var a=load.LoadFromStream(new MemoryStream(Emit(output)));var type=a.GetType("Model",true)!;foreach(string cn in new[]{"C","D"}){var c=(XmlSerializerContext)Activator.CreateInstance(a.GetType(cn,true)!)!;var i=c.GetTypeInfo(type)!;var p=i.Properties.Single(p=> string.Equals(p.Name, "Data", StringComparison.Ordinal));Assert.True(p.IsGetNullable);Assert.True(p.IsSetNullable);Assert.False(i.Properties.Single(p=> string.Equals(p.Name, "Items", StringComparison.Ordinal)).IsSetNullable);Assert.NotNull(XmlSerializer.Deserialize("<Model><Data xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>",type,c));Assert.Throws<System.Text.Xml.XmlProcessingException>(()=>XmlSerializer.Deserialize("<Model><Items xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Model>",type,c));var value=XmlSerializer.Deserialize("<Model><Items><Item xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></Items></Model>",type,c)!;Assert.Null(Assert.Single((IEnumerable<string?>)type.GetProperty("Items")!.GetValue(value)!));Assert.Null(XmlSerializer.Deserialize("<Model xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/>",type,c));}var rf=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!;Assert.True(rf.Properties.Single(p=> string.Equals(p.Name, "Data", StringComparison.Ordinal)).IsSetNullable);}finally{load.Unload();}
    }
    private static IEnumerable<(OpCode Op,MethodBase Target)> Edges(MethodInfo method)
    {
        var bytes=method.GetMethodBody()?.GetILAsByteArray();if(bytes is null)yield break;var codes=typeof(OpCodes).GetFields(BindingFlags.Public|BindingFlags.Static).Where(f=>f.FieldType==typeof(OpCode)).Select(f=>(OpCode)f.GetValue(null)!).ToDictionary(o=>o.Value);for(int i=0;i<bytes.Length;){short value=bytes[i++]==0xfe?unchecked((short)(0xfe00|bytes[i++])):bytes[i-1];var op=codes[value];if(op.OperandType==OperandType.InlineMethod)yield return(op,method.Module.ResolveMethod(BitConverter.ToInt32(bytes,i),method.DeclaringType?.GetGenericArguments(),method.GetGenericArguments())!);i+=op.OperandType switch{OperandType.InlineNone=>0,OperandType.ShortInlineBrTarget or OperandType.ShortInlineI or OperandType.ShortInlineVar=>1,OperandType.InlineVar=>2,OperandType.InlineI8 or OperandType.InlineR=>8,OperandType.InlineSwitch=>4+4*BitConverter.ToInt32(bytes,i),_=>4};}
    }
}
