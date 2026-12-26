using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class NullableAnnotationTests
{
    private const string Xsi="http://www.w3.org/2001/XMLSchema-instance";
    private const string Nil="<n><Name xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></n>";
    private static XmlSerializerOptions Options(bool flag=true)=>new(){RespectNullableAnnotations=flag};
    private static XmlPropertyInfo Member(bool get=false,bool set=false,XmlMemberKind kind=XmlMemberKind.Element,bool required=false,Type? type=null,Func<object,object?,bool>? predicate=null)=>new("Name",type??typeof(string),o=>((NullableManual)o).Name,(o,v)=>((NullableManual)o).Name=v,kind,"",required,0,predicate,get,set);
    private static XmlTypeInfo<NullableManual> Info(XmlPropertyInfo member,Func<object?[],NullableManual>? creator=null)=>creator is null?new("n",()=>new(),[member]):new("n",null,[member],"",null,null,null,null,null,creator,[member],[null],[]);
    private static NullableManual Read(int route,string xml,XmlSerializerOptions options,XmlTypeInfo<NullableManual> info)
    {
        var bytes=Encoding.UTF8.GetBytes(xml);using var stream=new MemoryStream(bytes);var value=route switch{0=>S.Deserialize(xml,options,info),1=>(NullableManual?)S.Deserialize(xml,options,(XmlTypeInfo)info),2=>S.Deserialize(xml.AsSpan(),options,info),3=>(NullableManual?)S.Deserialize(xml.AsSpan(),options,(XmlTypeInfo)info),4=>S.Deserialize(bytes.AsSpan(),options,info),5=>(NullableManual?)S.Deserialize(bytes.AsSpan(),options,(XmlTypeInfo)info),6=>S.Deserialize(stream,options,info),_=>(NullableManual?)S.Deserialize(stream,options,(XmlTypeInfo)info)};Assert.True(stream.CanRead);return Assert.IsType<NullableManual>(value);
    }
    private static string Write(int route,NullableManual value,XmlSerializerOptions options,XmlTypeInfo<NullableManual> info)
    {
        using var stream=new MemoryStream();string xml;switch(route){case 0:xml=S.Serialize(value,options,info);break;case 1:xml=S.Serialize(value,options,(XmlTypeInfo)info);break;case 2:xml=Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value,options,info));break;case 3:xml=Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value,options,(XmlTypeInfo)info));break;case 4:S.Serialize(stream,value,options,info);xml=Encoding.UTF8.GetString(stream.ToArray());break;default:S.Serialize(stream,value,options,(XmlTypeInfo)info);xml=Encoding.UTF8.GetString(stream.ToArray());break;}Assert.True(stream.CanWrite);return xml;
    }
    [Fact]
    public void Immutable_independent_flags_keep_legacy_type_defaults_exact_overloads_validation_and_no_probes()
    {
        Assert.Equal(new[]{7,8,9,11,12,13},typeof(XmlPropertyInfo).GetConstructors().Select(c=>c.GetParameters().Length).Order());Assert.False(typeof(XmlPropertyInfo).GetProperty(nameof(XmlPropertyInfo.IsGetNullable))!.CanWrite);Assert.False(typeof(XmlPropertyInfo).GetProperty(nameof(XmlPropertyInfo.IsSetNullable))!.CanWrite);
        foreach(Type type in new[]{typeof(string),typeof(int?),typeof(string[])})foreach(var p in new XmlPropertyInfo[]{new("v",type,_=>null,null),new("v",type,_=>null,null,XmlMemberKind.Element,"",false,0),new("v",type,_=>null,null,XmlMemberKind.Element,"",false,0,null)}){Assert.True(p.IsGetNullable);Assert.True(p.IsSetNullable);}
        var old=new XmlPropertyInfo("v",typeof(int),_=>1,null);Assert.False(old.IsGetNullable);Assert.False(old.IsSetNullable);int probes=0;var owned=new XmlPropertyInfo("v",typeof(string),_=>{probes++;throw new Exception();},(_,_)=>probes++,XmlMemberKind.Element,"",false,-9,(_,_)=>{probes++;throw new Exception();},false,true);Assert.False(owned.IsGetNullable);Assert.True(owned.IsSetNullable);Assert.Equal(-9,owned.Order);Assert.Equal(0,probes);
        foreach(bool get in new[]{false,true})foreach(bool set in new[]{false,true}){if(!get&&!set)continue;var e=Assert.Throws<ArgumentException>(()=>new XmlPropertyInfo("v",typeof(int),_=>1,null,XmlMemberKind.Element,"",false,0,null,get,set));Assert.Equal(get?"isGetNullable":"isSetNullable",e.ParamName);}
        Assert.Equal("propertyType",Assert.Throws<ArgumentNullException>(()=>new XmlPropertyInfo("v",null!,_=>null,null,XmlMemberKind.Element,"",false,0,null,true,true)).ParamName);Assert.Throws<ArgumentNullException>(()=>new XmlPropertyInfo("v",typeof(string),null!,null,XmlMemberKind.Element,"",false,0,null,false,false));Assert.Throws<XmlProcessingException>(()=>new XmlPropertyInfo("bad name",typeof(int),_=>1,null,XmlMemberKind.Element,"",false,0,null,true,true));
    }
    [Fact]
    public void Default_copy_freeze_context_actual_options_and_shared_metadata_remain_independent()
    {
        Assert.False(new XmlSerializerOptions().RespectNullableAnnotations);Assert.False(new XmlSourceGenerationOptionsAttribute().RespectNullableAnnotations);Assert.False(XmlSerializerOptions.Default.RespectNullableAnnotations);
        foreach(XmlSerializerContext c in new XmlSerializerContext[]{new NullableDefault(),new NullableMetadata()}){Assert.True(c.Options.RespectNullableAnnotations);Assert.True(c.Options.IsReadOnly);Assert.Throws<InvalidOperationException>(()=>c.Options.RespectNullableAnnotations=true);var info=c.GetTypeInfo(typeof(NullableAutomatic))!;Assert.False(info.Properties.Single().IsSetNullable);var copy=new XmlSerializerOptions(c.Options);Assert.True(copy.RespectNullableAnnotations);Assert.False(copy.IsReadOnly);copy.RespectNullableAnnotations=false;Assert.Null(S.Deserialize<NullableAutomatic>("<NullableAutomatic><Name xmlns:i='"+Xsi+"' i:nil='true'/></NullableAutomatic>",copy)!.Name);Assert.True(c.Options.RespectNullableAnnotations);var trueOperation=Options();Assert.Throws<XmlProcessingException>(()=>S.Deserialize("<NullableAutomatic><Name xmlns:i='"+Xsi+"' i:nil='true'/></NullableAutomatic>",trueOperation,info));copy.MakeReadOnly();Assert.Throws<InvalidOperationException>(()=>copy.RespectNullableAnnotations=false);}
        var supplied=Options(false);var suppliedContext=new NullableDefault(supplied);Assert.Same(supplied,suppliedContext.Options);Assert.False(suppliedContext.Options.RespectNullableAnnotations);Assert.True(supplied.IsReadOnly);Assert.False(new NullableFalse().Options.RespectNullableAnnotations);
    }
    [Fact]
    public void Eight_read_transports_check_present_values_before_creators_but_not_missing_defaults_or_legacy_owners()
    {
        int created=0;var info=Info(Member(),a=>{created++;return new(){Name=a[0]};});for(int route=0;route<8;route++){int before=created;Assert.Throws<XmlProcessingException>(()=>Read(route,Nil,Options(),info));Assert.Equal(before,created);Assert.Null(Read(route,Nil,Options(false),info).Name);Assert.Null(Read(route,"<n/>",Options(),info).Name);Assert.Equal("",Read(route,"<n><Name/></n>",Options(),info).Name);Assert.Equal("x",Read(route,"<n><Name>x</Name></n>",Options(),info).Name);Assert.Null(Read(route,Nil,Options(),Info(new XmlPropertyInfo("Name",typeof(string),o=>((NullableManual)o).Name,(o,v)=>((NullableManual)o).Name=v))).Name);}
        Assert.Null(S.Deserialize("<n xmlns:i='"+Xsi+"' i:nil='true'/>",Options(),info));
    }
    [Fact]
    public void Six_write_transports_preserve_predicate_and_null_omission_before_nullable_and_XML_representation_checks()
    {
        for(int route=0;route<6;route++){Assert.Throws<XmlProcessingException>(()=>Write(route,new(),Options(),Info(Member())));Assert.Contains("nil=\"true\"",Write(route,new(),Options(false),Info(Member())));Assert.Contains("nil=\"true\"",Write(route,new(),Options(),Info(Member(get:true))));var ignore=Options();ignore.IgnoreNullValues=true;Assert.Equal("<n />",Write(route,new(),ignore,Info(Member())));Assert.Equal("<n />",Write(route,new(),Options(),Info(Member(kind:XmlMemberKind.Attribute))));Assert.Throws<XmlProcessingException>(()=>Write(route,new(),Options(),Info(Member(get:true,kind:XmlMemberKind.Attribute,required:true))));Assert.Throws<XmlProcessingException>(()=>Write(route,new(),Options(),Info(Member(get:true,kind:XmlMemberKind.Text))));Assert.Equal("<n />",Write(route,new(),Options(),Info(Member(predicate:(_,_)=>false))));Assert.Throws<XmlProcessingException>(()=>Write(route,new(),Options(),Info(Member(get:true,required:true,predicate:(_,_)=>false))));}
        var text=Info(Member(set:false,kind:XmlMemberKind.Text,type:typeof(int?)));Assert.Throws<XmlProcessingException>(()=>S.Deserialize("<n/>",Options(),text));Assert.Null(S.Deserialize("<n/>",Options(false),text)!.Name);Assert.Throws<XmlProcessingException>(()=>S.Serialize(new NullableManual(),Options(),text));Assert.Equal("<n />",S.Serialize(new NullableManual(),Options(),Info(Member(get:true,set:true,kind:XmlMemberKind.Text,type:typeof(int?)))));
        var required=Info(Member(get:true,set:true,required:true));Assert.Null(S.Deserialize(Nil,Options(),required)!.Name);Assert.Contains("nil=\"true\"",S.Serialize(new NullableManual(),Options(),required));Assert.Throws<XmlProcessingException>(()=>S.Deserialize("<n/>",Options(),required));
    }
    [Fact]
    public void Automatic_prefix_input_is_not_getter_nullability_and_missing_null_defaults_are_not_postconditions()
    {
        foreach(var info in new[]{ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(NullableArgument))!,new NullableDefault().GetTypeInfo(typeof(NullableArgument))!,new NullableMetadata().GetTypeInfo(typeof(NullableArgument))!}){var p=Assert.Single(info.Properties);Assert.True(p.IsGetNullable);Assert.False(p.IsSetNullable);Assert.Single(info.ConstructorParameters);Assert.Empty(info.RequiredConstructorParameters);Assert.Null(Assert.IsType<NullableArgument>(S.Deserialize("<NullableArgument/>",Options(),info)).Name);Assert.Throws<XmlProcessingException>(()=>S.Deserialize("<NullableArgument><Name xmlns:i='"+Xsi+"' i:nil='true'/></NullableArgument>",Options(),info));Assert.Null(Assert.IsType<NullableArgument>(S.Deserialize("<NullableArgument><Name xmlns:i='"+Xsi+"' i:nil='true'/></NullableArgument>",Options(false),info)).Name);}
        foreach(var info in new[]{ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(NullableSeed))!,new NullableDefault().GetTypeInfo(typeof(NullableSeed))!,new NullableMetadata().GetTypeInfo(typeof(NullableSeed))!}){Assert.Equal(2,info.ConstructorParameters.Count);Assert.False(info.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsSetNullable);Assert.Null(Assert.IsType<NullableSeed>(S.Deserialize("<NullableSeed/>",Options(),info)).Name);Assert.Throws<XmlProcessingException>(()=>S.Deserialize("<NullableSeed><Name xmlns:i='"+Xsi+"' i:nil='true'/></NullableSeed>",Options(),info));}
    }
    [Fact]
    public void Required_creation_suffixes_and_genuine_Sets_do_not_waive_nonnull_inputs_or_parameter_occurrence()
    {
        foreach(XmlSerializerContext c in new XmlSerializerContext[]{new NullableDefault(),new NullableMetadata()}){var info=c.GetTypeInfo(typeof(NullableNoSets))!;Assert.True(info.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsRequired);Assert.False(info.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsSetNullable);Assert.Single(info.RequiredConstructorParameters);Assert.Throws<XmlProcessingException>(()=>S.Deserialize<NullableNoSets>("<NullableNoSets><Id>0</Id><Name xmlns:i='"+Xsi+"' i:nil='true'/></NullableNoSets>",c));Assert.Throws<XmlProcessingException>(()=>S.Deserialize<NullableNoSets>("<NullableNoSets/>",c));Assert.Equal("x",S.Deserialize<NullableNoSets>("<NullableNoSets><Id>0</Id><Name>x</Name></NullableNoSets>",c)!.Name);var sets=c.GetTypeInfo(typeof(NullableSets))!;Assert.False(sets.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsRequired);Assert.False(sets.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsSetNullable);Assert.Equal("seed",S.Deserialize<NullableSets>("<NullableSets/>",c)!.Name);var both=Options();both.RespectRequiredConstructorParameters=true;Assert.Throws<XmlProcessingException>(()=>S.Deserialize("<NullableSets/>",both,sets));Assert.Throws<XmlProcessingException>(()=>S.Deserialize<NullableSets>("<NullableSets><Name xmlns:i='"+Xsi+"' i:nil='true'/></NullableSets>",c));}
        Assert.Throws<NotSupportedException>(()=>ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(NullableNoSets)));
    }
    [Fact]
    public void Actual_converter_results_getter_predicate_faults_and_opaque_root_authority_are_not_reinterpreted()
    {
        var converter=new NullableConverter();var options=Options();options.Converters.Add(converter);Assert.Throws<XmlProcessingException>(()=>S.Deserialize("<n><Name>x</Name></n>",options,Info(Member())));Assert.Equal(1,converter.Reads);Assert.Throws<XmlProcessingException>(()=>S.Deserialize(Nil,options,Info(Member())));Assert.Equal(1,converter.Reads);Assert.Throws<XmlProcessingException>(()=>S.Serialize(new NullableManual(),options,Info(Member())));Assert.Equal(0,converter.Writes);Assert.Contains("nil=\"true\"",S.Serialize(new NullableManual{Name="x"},options,Info(Member())));Assert.Equal(1,converter.Writes);
        var fault=new ApplicationException("owned");int gets=0,predicates=0;var p=new XmlPropertyInfo("Name",typeof(string),_=>{gets++;return null;},(_,_)=>throw fault,XmlMemberKind.Element,"",false,0,(_,_)=>{predicates++;throw fault;},false,false);Assert.Same(fault,Assert.Throws<ApplicationException>(()=>S.Serialize(new NullableManual(),Options(),Info(p))));Assert.Equal(1,gets);Assert.Equal(1,predicates);var setter=new XmlPropertyInfo("Name",typeof(string),_=>null,(_,_)=>throw fault,XmlMemberKind.Element,"",false,0,null,true,false);Assert.Throws<XmlProcessingException>(()=>S.Deserialize(Nil,Options(),Info(setter)));Assert.Same(fault,Assert.Throws<ApplicationException>(()=>S.Deserialize(Nil,Options(false),Info(setter))));
        var root=new NullableRootConverter();var rootOptions=Options();rootOptions.Converters.Add(root);var empty=new XmlTypeInfo<NullableManual>("n",null,[]);Assert.Null(S.Deserialize("<n/>",rootOptions,empty));Assert.Equal(1,root.Reads);Assert.Null(S.Deserialize("<n xmlns:i='"+Xsi+"' i:nil='true'/>",rootOptions,empty));Assert.Equal(1,root.Reads);
    }
    [Fact]
    public void Namespace_case_duplicate_DTD_quota_and_owned_source_faults_keep_native_precedence_and_input_ownership()
    {
        int created=0;var p=new XmlPropertyInfo("wire",typeof(string),o=>((NullableManual)o).Name,(o,v)=>((NullableManual)o).Name=v,XmlMemberKind.Element,"urn:n",false,0,null,false,false);var info=Info(p,a=>{created++;return new(){Name=a[0]};});const string good="<n><x:wire xmlns:x='urn:n'>x</x:wire></n>";foreach(string bad in new[]{"<!DOCTYPE n [<!ENTITY x 'x'>]>"+good,good.Replace("</n>","<x:wire xmlns:x='urn:n'>y</x:wire></n>")})Assert.Throws<XmlProcessingException>(()=>S.Deserialize(bad,Options(),info));Assert.Equal(0,created);var unknown=Options();unknown.UnmappedMemberHandling=XmlUnmappedMemberHandling.Disallow;Assert.Throws<XmlProcessingException>(()=>S.Deserialize(good.Replace("urn:n","urn:wrong"),unknown,info));var quota=Options();quota.MaxCharactersInDocument=10;Assert.Throws<XmlProcessingException>(()=>S.Deserialize(good,quota,info));Assert.Equal(0,created);var fold=Options();fold.PropertyNameCaseInsensitive=true;Assert.Equal("x",S.Deserialize(good.Replace(":wire",":WIRE"),fold,info)!.Name);using var source=new NullableSource();Assert.Same(source.Failure,Assert.Throws<IOException>(()=>S.Deserialize(source,Options(),info)));Assert.False(source.Disposed);
    }
    [Fact]
    public void Repeated_parallel_reads_share_immutable_facts_but_never_share_escaping_creator_arrays()
    {
        var arrays=new ConcurrentBag<object?[]>();var member=Member();var info=Info(member,a=>{arrays.Add(a);return new(){Name=a[0]};});var options=Options();Parallel.For(0,16,_=>Assert.Equal("x",S.Deserialize("<n><Name>x</Name></n>",options,info)!.Name));Assert.Equal(16,arrays.Count);Assert.Equal(16,arrays.Distinct(ReferenceEqualityComparer.Instance).Count());Assert.All(arrays,a=>Assert.Equal("x",Assert.Single(a)));Assert.True(options.IsReadOnly);Assert.False(member.IsGetNullable);Assert.False(member.IsSetNullable);Assert.Throws<XmlProcessingException>(()=>S.Deserialize(Nil,options,info));Assert.Equal(16,arrays.Count);Assert.Null(S.Deserialize(Nil,Options(false),info)!.Name);Assert.Equal(17,arrays.Count);Assert.Null(Assert.Single(arrays.Single(a=>a[0]==null)));
    }
    private sealed class NullableConverter:XmlConverter<string>{public int Reads,Writes;public override string? Read(global::CoreXml.CoreXmlReader r,XmlSerializerOptions o){Reads++;r.Skip();return null;}public override void Write(global::CoreXml.CoreXmlWriter w,string v,XmlSerializerOptions o){Writes++;w.WriteAttributeString("xsi","nil",Xsi,"true");}}
    private sealed class NullableRootConverter:XmlConverter<NullableManual>{public int Reads;public override NullableManual? Read(global::CoreXml.CoreXmlReader r,XmlSerializerOptions o){Reads++;r.Skip();return null;}public override void Write(global::CoreXml.CoreXmlWriter w,NullableManual v,XmlSerializerOptions o){}}
    private sealed class NullableSource:Stream{public readonly IOException Failure=new("owned source");public bool Disposed;public override int Read(byte[]b,int o,int n)=>throw Failure;public override int Read(Span<byte>b)=>throw Failure;protected override void Dispose(bool d){Disposed=true;base.Dispose(d);}public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}public override void Flush()=>throw new NotSupportedException();public override long Seek(long o,SeekOrigin s)=>throw new NotSupportedException();public override void SetLength(long n)=>throw new NotSupportedException();public override void Write(byte[]b,int o,int n)=>throw new NotSupportedException();}
}
public sealed class NullableManual{public object? Name{get;set;}}
public sealed class NullableAutomatic{public string Name{get;set;}=null!;}
public sealed class NullableArgument(string name=null!){public string? Name{get;}=name;}
public sealed class NullableSeed(int id){public int Id{get;}=id;public string Name{get;init;}="seed";}
public sealed class NullableNoSets(int id){public int Id{get;}=id;public required string Name{get;set;}="seed";}
public sealed class NullableSets{[SetsRequiredMembers]public NullableSets(int id){Id=id;}public int Id{get;}public required string Name{get;set;}="seed";}
[XmlSourceGenerationOptions(RespectNullableAnnotations=true)][XmlSerializable(typeof(NullableAutomatic))][XmlSerializable(typeof(NullableArgument))][XmlSerializable(typeof(NullableSeed))][XmlSerializable(typeof(NullableNoSets))][XmlSerializable(typeof(NullableSets))]public partial class NullableDefault:XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata,RespectNullableAnnotations=true)][XmlSerializable(typeof(NullableAutomatic))][XmlSerializable(typeof(NullableArgument))][XmlSerializable(typeof(NullableSeed))][XmlSerializable(typeof(NullableNoSets))][XmlSerializable(typeof(NullableSets))]public partial class NullableMetadata:XmlSerializerContext;
[XmlSourceGenerationOptions(RespectNullableAnnotations=false)][XmlSerializable(typeof(NullableAutomatic))]public partial class NullableFalse:XmlSerializerContext;
