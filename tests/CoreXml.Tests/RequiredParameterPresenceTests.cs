using System.Collections.Concurrent;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using Xunit;
using S = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class RequiredParameterPresenceTests
{
    private const string Xsi = "http://www.w3.org/2001/XMLSchema-instance";
    private const string ManualWire = "<manual><Id>0</Id><Name xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Value>2</Value></manual>";
    private const string AutoWire = "<presence id='0' enabled='false'><n:wire xmlns:n='urn:name' xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/><Two>2</Two><One>1</One></presence>";
    private static XmlSerializerOptions Options(bool respect) => new() { RespectRequiredConstructorParameters = respect };
    private static XmlTypeInfo[] AutoDefinitions() => [ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(typeof(PresenceAuto))!, new PresenceDefault().GetTypeInfo(typeof(PresenceAuto))!, new PresenceMetadata().GetTypeInfo(typeof(PresenceAuto))!];
    private static XmlPropertyInfo[] Members() => [new("Id", typeof(int), o => ((PresenceManual)o).Id, null), new("Name", typeof(string), o => ((PresenceManual)o).Name, null), new("Flag", typeof(bool), o => ((PresenceManual)o).Flag, null), new("Value", typeof(int), o => ((PresenceManual)o).Value, (o,v) => ((PresenceManual)o).Value=(int)v!)];
    private static XmlTypeInfo<PresenceManual> Manual(ConcurrentBag<object?[]>? arrays = null, bool legacy = false, bool callbacks = true)
    {
        var m = Members(); Func<object?[], PresenceManual> creator = a => { arrays?.Add(a); return new((int)a[0]!, (string?)a[1]) { Flag=(bool)a[2]! }; };
        Action<object>? before = callbacks ? o => ((PresenceManual)o).Hit("before") : null, after = callbacks ? o => ((PresenceManual)o).Hit("after") : null;
        return legacy ? new("manual", null, m, "", null, null, before, after, null, creator, m.Take(3), [0,null,false]) : new("manual", null, m, "", null, null, before, after, null, creator, m.Take(3), [0,null,false], m.Take(2));
    }
    private static PresenceManual Read(int route, string xml, XmlSerializerOptions options, XmlTypeInfo<PresenceManual> info)
    {
        byte[] bytes=Encoding.UTF8.GetBytes(xml); using var stream=new MemoryStream(bytes);
        var value=route switch { 0=>S.Deserialize(xml, options, info), 1=>(PresenceManual?)S.Deserialize(xml, options, (XmlTypeInfo)info), 2=>S.Deserialize(xml.AsSpan(), options, info), 3=>(PresenceManual?)S.Deserialize(xml.AsSpan(), options, (XmlTypeInfo)info), 4=>S.Deserialize(bytes.AsSpan(), options, info), 5=>(PresenceManual?)S.Deserialize(bytes.AsSpan(), options, (XmlTypeInfo)info), 6=>S.Deserialize(stream, options, info), _=>(PresenceManual?)S.Deserialize(stream, options, (XmlTypeInfo)info) };
        Assert.True(stream.CanRead); return Assert.IsType<PresenceManual>(value);
    }
    [Fact]
    public void Required_subset_is_exact_owned_ordered_readonly_and_bounded_without_model_delegate_probes()
    {
        int probes=0; var id=new XmlPropertyInfo("Id",typeof(int),_=>{probes++;throw new Exception();},null); var name=new XmlPropertyInfo("Name",typeof(string),_=>{probes++;throw new Exception();},null); var ordinary=new XmlPropertyInfo("Value",typeof(int),_=>{probes++;throw new Exception();},(_,_)=>probes++);
        XmlTypeInfo Build(IEnumerable<XmlPropertyInfo> required) => new(typeof(PresenceManual),"manual",null,[id,name,ordinary],"",null,null,null,null,null,_=>{probes++;throw new Exception();},[id,name],[0,null],required);
        var input=new[]{name,id}; var info=Build(input); input[0]=ordinary; Assert.Equal(new[]{name,id},info.RequiredConstructorParameters); Assert.Same(id,info.ConstructorParameters[0]); Assert.False(typeof(XmlTypeInfo).GetProperty(nameof(XmlTypeInfo.RequiredConstructorParameters))!.CanWrite);
        var view=Assert.IsAssignableFrom<IList<XmlPropertyInfo>>(info.RequiredConstructorParameters); Assert.Throws<NotSupportedException>(()=>view[0]=id); Assert.Empty(Build([]).RequiredConstructorParameters);
        Assert.Equal("requiredConstructorParameters",Assert.Throws<ArgumentNullException>(()=>Build(null!)).ParamName);
        foreach(var invalid in new XmlPropertyInfo[][]{[null!],[id,id],[ordinary],[new("Id",typeof(int),_=>0,null)]}) Assert.Equal("requiredConstructorParameters",Assert.Throws<ArgumentException>(()=>Build(invalid)).ParamName);
        int moves=0; IEnumerable<XmlPropertyInfo> Endless(){while(true){if(++moves>33)throw new Exception("unbounded");yield return id;}} Assert.Throws<ArgumentException>(()=>Build(Endless())); Assert.Equal(33,moves); Assert.Equal(0,probes);
        var all=Enumerable.Range(0,32).Select(i=>new XmlPropertyInfo("P"+i,typeof(int),_=>0,null)).ToArray(); var maximum=new XmlTypeInfo<PresenceManual>("manual",null,all,"",null,null,null,null,null,_=>new(0,null),all,Enumerable.Repeat<object?>(0,32),all); Assert.Equal(32,maximum.RequiredConstructorParameters.Count);
        Assert.Empty(Manual(legacy:true).RequiredConstructorParameters); Assert.Empty(new XmlTypeInfo<PresenceManual>("manual",null,[]).RequiredConstructorParameters);
        var typed=Manual(); var untyped=new XmlTypeInfo(typed.Type,"manual",null,typed.Properties,"",null,null,null,null,null,typed.CreateObjectWithArgs!,typed.ConstructorParameters,typed.ConstructorParameterDefaults,typed.RequiredConstructorParameters); Assert.Equal(typed.RequiredConstructorParameters,untyped.RequiredConstructorParameters); Assert.All(untyped.RequiredConstructorParameters,p=>Assert.Contains(p,untyped.ConstructorParameters));
    }
    [Fact]
    public void Option_defaults_copy_freeze_and_contrary_operation_settings_do_not_bind_metadata_to_an_owner()
    {
        Assert.False(new XmlSerializerOptions().RespectRequiredConstructorParameters); Assert.False(new XmlSourceGenerationOptionsAttribute().RespectRequiredConstructorParameters); Assert.False(XmlSerializerOptions.Default.RespectRequiredConstructorParameters);
        var info=Manual(); var owner=new PresenceManualContext(info); Assert.True(owner.Options.RespectRequiredConstructorParameters); Assert.Same(owner,owner.Options.TypeInfoResolver); Assert.True(owner.Options.IsReadOnly); Assert.Throws<InvalidOperationException>(()=>owner.Options.RespectRequiredConstructorParameters=true);
        var copy=new XmlSerializerOptions(owner.Options); Assert.True(copy.RespectRequiredConstructorParameters); Assert.False(copy.IsReadOnly); copy.RespectRequiredConstructorParameters=false; Assert.True(owner.Options.RespectRequiredConstructorParameters); Assert.Same(owner,copy.TypeInfoResolver);
        Assert.Throws<XmlProcessingException>(()=>S.Deserialize<PresenceManual>("<manual/>",owner)); Assert.Equal(0,S.Deserialize<PresenceManual>("<manual/>",copy)!.Id); Assert.Equal(2,info.RequiredConstructorParameters.Count); Assert.All(info.Properties,p=>Assert.False(p.IsRequired));
        copy.MakeReadOnly(); Assert.Throws<InvalidOperationException>(()=>copy.RespectRequiredConstructorParameters=false); Assert.False(copy.RespectRequiredConstructorParameters);
        foreach(XmlSerializerContext c in new XmlSerializerContext[]{new PresenceDefault(),new PresenceMetadata()}) { Assert.True(c.Options.RespectRequiredConstructorParameters); var actual=Options(false); actual.TypeInfoResolver=c; Assert.Equal(0,S.Deserialize<PresenceAuto>("<presence/>",actual)!.Id); Assert.True(c.Options.RespectRequiredConstructorParameters); }
        var supplied=Options(false); var suppliedContext=new PresenceDefault(supplied); Assert.Same(supplied,suppliedContext.Options); Assert.False(suppliedContext.Options.RespectRequiredConstructorParameters); Assert.True(supplied.IsReadOnly);
        var falseContext=new PresenceFalse(); Assert.False(falseContext.Options.RespectRequiredConstructorParameters); var explicitTrue=Options(true); explicitTrue.TypeInfoResolver=falseContext; Assert.Throws<XmlProcessingException>(()=>S.Deserialize<PresenceAuto>("<presence/>",explicitTrue));
    }
    [Fact]
    public void Eight_public_metadata_transports_use_presence_not_zero_null_or_logical_slot_count_and_keep_legacy_authority()
    {
        PresenceManual.Phase=null; var info=Manual();
        for(int route=0;route<8;route++) { int before=PresenceManual.Created; Assert.Throws<XmlProcessingException>(()=>Read(route,"<manual><Id>0</Id></manual>",Options(true),info)); Assert.Equal(before,PresenceManual.Created); var p=Read(route,ManualWire,Options(true),info); Assert.Equal(0,p.Id); Assert.Null(p.Name); Assert.False(p.Flag); Assert.Equal(2,p.Value); Assert.Equal(new[]{"ctor","flag","before","value","after"},p.Trace, StringComparer.Ordinal); var missing=Read(route,"<manual/>",Options(false),info); Assert.Equal(0,missing.Id); Assert.Null(missing.Name); Assert.False(missing.Flag); Assert.Equal(new[]{"ctor","flag","before","after"},missing.Trace, StringComparer.Ordinal); Assert.Equal(0,Read(route,"<manual/>",Options(true),Manual(legacy:true)).Id); }
        var m=Members(); Assert.Throws<ArgumentException>(()=>new XmlTypeInfo<PresenceManual>("manual",null,m,"",null,null,null,null,null,a=>new((int)a[0]!,null){Flag=(bool)a[1]!},[m[0],m[2]],[3,false],[m[2]])); var initializerRequired=new XmlTypeInfo<PresenceManual>("manual",null,m,"",null,null,null,null,null,a=>new((int)a[0]!, (string?)a[1]){Flag=(bool)a[2]!},m.Take(3),[3,null,false],[m[2]]); Assert.Throws<XmlProcessingException>(()=>S.Deserialize("<manual/>",Options(true),initializerRequired)); Assert.False(S.Deserialize("<manual><Flag>false</Flag></manual>",Options(true),initializerRequired)!.Flag);
    }
    [Fact]
    public void Automatic_reflection_Default_Metadata_declare_only_real_nondefaulted_prefix_and_preserve_initializer_and_hook_phases()
    {
        foreach(var info in AutoDefinitions()) {
            Assert.Equal(new[]{"id","wire","enabled"},info.RequiredConstructorParameters.Select(p=>p.Name), StringComparer.Ordinal); Assert.Equal(new[]{"id","wire","enabled","Optional","Seed"},info.ConstructorParameters.Select(p=>p.Name), StringComparer.Ordinal); Assert.Equal(new object?[]{0,null,false,5,0},info.ConstructorParameterDefaults); Assert.All(info.Properties,p=>Assert.False(p.IsRequired)); Assert.All(info.RequiredConstructorParameters,p=>Assert.Contains(p,info.ConstructorParameters)); int before=PresenceAuto.Created;
            Assert.Throws<XmlProcessingException>(()=>S.Deserialize("<presence/>",Options(true),info)); Assert.Equal(before,PresenceAuto.Created); var p=Assert.IsType<PresenceAuto>(S.Deserialize(AutoWire,Options(true),info)); Assert.Equal(0,p.Id); Assert.Null(p.Name); Assert.False(p.Enabled); Assert.Equal(5,p.Optional); Assert.Equal(0,p.Seed); Assert.Equal(1,p.One); Assert.Equal(2,p.Two); Assert.Equal(new[]{"ctor","seed","before","two","one","after"},p.Trace, StringComparer.Ordinal); var missing=Assert.IsType<PresenceAuto>(S.Deserialize("<presence/>",Options(false),info)); Assert.Equal(5,missing.Optional); Assert.Equal(0,missing.Seed); Assert.Equal(111,missing.One); Assert.Equal(99,missing.Two);
        }
        foreach(var type in new[]{typeof(PresenceOptionalZero),typeof(PresenceOptionalNull),typeof(PresenceOptionalFive)}) { var i=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!; Assert.Empty(i.RequiredConstructorParameters); Assert.NotNull(S.Deserialize("<"+i.RootName.Name+"/>",Options(true),i)); }
    }
    [Fact]
    public void NoSets_required_SET_and_optional_INIT_suffixes_are_not_parameter_requirements_and_Sets_does_not_waive_real_parameters()
    {
        foreach(XmlSerializerContext c in new XmlSerializerContext[]{new PresenceDefault(),new PresenceMetadata()}) {
            var i=c.GetTypeInfo(typeof(PresenceNoSets))!; Assert.Equal("Id",Assert.Single(i.RequiredConstructorParameters).Name); Assert.Equal(3,i.ConstructorParameters.Count); Assert.True(i.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsRequired); Assert.NotNull(i.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).Set); int before=PresenceNoSets.Created;
            Assert.Throws<XmlProcessingException>(()=>S.Deserialize<PresenceNoSets>("<PresenceNoSets><Name>x</Name></PresenceNoSets>",c)); Assert.Equal(before,PresenceNoSets.Created); var p=S.Deserialize<PresenceNoSets>("<PresenceNoSets><Id>0</Id><Name xmlns:i='"+Xsi+"' i:nil='true'/></PresenceNoSets>",c)!; Assert.Equal(0,p.Id); Assert.Null(p.Name); Assert.Equal(0,p.Flag); Assert.Equal(new[]{"ctor","flag","name","before"},p.Trace, StringComparer.Ordinal);
            var falseOptions=Options(false); falseOptions.TypeInfoResolver=c; Assert.Throws<XmlProcessingException>(()=>S.Deserialize<PresenceNoSets>("<PresenceNoSets/>",falseOptions)); Assert.Equal(0,S.Deserialize<PresenceNoSets>("<PresenceNoSets><Name>x</Name></PresenceNoSets>",falseOptions)!.Id);
            var sets=c.GetTypeInfo(typeof(PresenceSets))!; Assert.Equal("Id",Assert.Single(sets.RequiredConstructorParameters).Name); Assert.False(sets.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsRequired); Assert.Throws<XmlProcessingException>(()=>S.Deserialize<PresenceSets>("<PresenceSets/>",c)); var ordinary=S.Deserialize<PresenceSets>("<PresenceSets><Id>0</Id><Plain>2</Plain><Name>x</Name></PresenceSets>",c)!; Assert.Equal(new[]{"ctor","before","plain","name"},ordinary.Trace, StringComparer.Ordinal); Assert.Equal("seed",S.Deserialize<PresenceSets>("<PresenceSets/>",falseOptions)!.Name);
            var whole=c.GetTypeInfo(typeof(PresenceWhole))!; Assert.True(whole.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsRequired); foreach(bool flag in new[]{false,true}) Assert.Contains("Name",Assert.Throws<XmlProcessingException>(()=>S.Deserialize("<PresenceWhole/>",Options(flag),whole)).Message);
        }
        Assert.Throws<NotSupportedException>(()=>S.Deserialize<PresenceNoSets>("<PresenceNoSets/>",Options(true)));
    }
    [Fact]
    public void Text_empty_and_nullable_nil_namespace_case_duplicate_unknown_security_and_source_guards_keep_existing_precedence()
    {
        foreach(var info in AutoDefinitions()) {
            int before=PresenceAuto.Created; foreach(string bad in new[]{"<presence id='0' enabled='false'><wire/></presence>",AutoWire.Replace("</presence>","<One>3</One></presence>"),"<!DOCTYPE presence [<!ENTITY x 'x'>]>"+AutoWire}) Assert.Throws<XmlProcessingException>(()=>S.Deserialize(bad,Options(true),info)); foreach(string bad in new[]{AutoWire.Replace("id='0'","id='bad'"),AutoWire.Replace("enabled='false'","enabled=''" )}) Assert.Throws<FormatException>(()=>S.Deserialize(bad,Options(true),info)); Assert.Equal(before,PresenceAuto.Created);
            var disallow=Options(true); disallow.UnmappedMemberHandling=XmlUnmappedMemberHandling.Disallow; Assert.Throws<XmlProcessingException>(()=>S.Deserialize(AutoWire.Replace("</presence>","<unknown/></presence>"),disallow,info)); var quota=Options(true);quota.MaxCharactersInDocument=10;Assert.Throws<XmlProcessingException>(()=>S.Deserialize(AutoWire,quota,info)); Assert.Equal(before,PresenceAuto.Created);
            var fold=Options(true);fold.PropertyNameCaseInsensitive=true; Assert.Equal(0,Assert.IsType<PresenceAuto>(S.Deserialize(AutoWire.Replace("id='0'","ID='0'").Replace(":wire",":WIRE"),fold,info)).Id); Assert.Throws<XmlProcessingException>(()=>S.Deserialize(AutoWire.Replace("id='0'","ID='0'"),Options(true),info)); Assert.Null(S.Deserialize("<presence xmlns:i='"+Xsi+"' i:nil='true'/>",Options(true),info));
        }
        foreach(XmlSerializerContext c in new XmlSerializerContext[]{new PresenceDefault(),new PresenceMetadata()}) { Assert.Equal("",S.Deserialize<PresenceText>("<PresenceText/>",c)!.Text); Assert.Null(S.Deserialize<PresenceNullableText>("<PresenceNullableText/>",c)!.Text); Assert.Equal(0,S.Deserialize<PresenceNullableText>("<PresenceNullableText>0</PresenceNullableText>",c)!.Text); Assert.Equal("",S.Deserialize<PresenceAttribute>("<PresenceAttribute value=''/>",c)!.Value); Assert.Throws<XmlProcessingException>(()=>S.Deserialize<PresenceAttribute>("<PresenceAttribute/>",c)); }
        using var source=new PresenceSource(); Assert.Same(source.Failure,Assert.Throws<IOException>(()=>S.Deserialize(source,Options(true),Manual()))); Assert.False(source.Disposed);
    }
    [Fact]
    public void Owned_phase_faults_and_escaping_arrays_are_not_retried_rolled_back_cleared_or_reused_under_concurrent_reads()
    {
        var arrays=new ConcurrentBag<object?[]>(); var info=Manual(arrays);
        try { foreach(string phase in new[]{"ctor","flag","before","value","after"}) { PresenceManual.Phase=phase; int before=PresenceManual.Created; Assert.Same(PresenceManual.Failure,Assert.Throws<ApplicationException>(()=>S.Deserialize(ManualWire,Options(true),info))); Assert.Equal(before+1,PresenceManual.Created); Assert.Equal(phase,PresenceManual.Last!.Trace.Last()); Assert.False(PresenceManual.Last.Disposed); } } finally {PresenceManual.Phase=null;}
        var options=Options(true); Parallel.For(0,16,_=>{var p=S.Deserialize(ManualWire,options,info)!;Assert.Equal(2,p.Value);Assert.Null(p.Name);}); Assert.Equal(21,arrays.Count);Assert.Equal(21,arrays.Distinct(ReferenceEqualityComparer.Instance).Count());Assert.All(arrays,a=>Assert.Equal(new object?[]{0,null,false},a));
        int entered=0;var m=Members();var owned=new XmlTypeInfo<PresenceManual>("manual",null,m,"",null,null,null,null,null,_=>{entered++;throw PresenceManual.Failure;},m.Take(3),[0,null,false],m.Take(2));Assert.Throws<XmlProcessingException>(()=>S.Deserialize("<manual/>",Options(true),owned));Assert.Equal(0,entered);Assert.Same(PresenceManual.Failure,Assert.Throws<ApplicationException>(()=>S.Deserialize(ManualWire,Options(true),owned)));Assert.Equal(1,entered);
    }
    [Fact]
    public void Constructor_presence_is_input_only_and_never_promotes_whole_required_output_or_nullable_annotations()
    {
        foreach(var info in AutoDefinitions()) { var p=Assert.IsType<PresenceAuto>(S.Deserialize(AutoWire,Options(true),info));var o=Options(true);o.IgnoreNullValues=true;string xml=S.Serialize(p,o,info);Assert.DoesNotContain("wire",xml);Assert.All(info.Properties,m=>Assert.False(m.IsRequired));Assert.Throws<XmlProcessingException>(()=>S.Deserialize(xml,Options(true),info)); }
        var manual=Manual();var value=S.Deserialize(ManualWire,Options(true),manual)!;var options=Options(true);options.IgnoreNullValues=true;Assert.Equal("<manual><Id>0</Id><Flag>false</Flag><Value>2</Value></manual>",S.Serialize(value,options,manual));
        var m=Members();var suppressed=new XmlPropertyInfo("Name",typeof(string),o=>((PresenceManual)o).Name,null,XmlMemberKind.Element,"",false,0,(_,_)=>false);m[1]=suppressed;var predicate=new XmlTypeInfo<PresenceManual>("manual",null,m,"",null,null,null,null,null,a=>new((int)a[0]!, (string?)a[1]){Flag=(bool)a[2]!},m.Take(3),[0,null,false],[m[1]]);Assert.DoesNotContain("Name",S.Serialize(new PresenceManual(0,"x"),Options(true),predicate));
        foreach(XmlSerializerContext c in new XmlSerializerContext[]{new PresenceDefault(),new PresenceMetadata()}) { var whole=S.Deserialize<PresenceWhole>("<PresenceWhole><Id>0</Id><Name xmlns:i='"+Xsi+"' i:nil='true'/></PresenceWhole>",c)!;Assert.Contains("nil=\"true\"",S.Serialize(whole,options,c.GetTypeInfo(typeof(PresenceWhole))!)); }
    }
    [Fact]
    public void Explicit_legacy_factory_and_opaque_converter_remain_authoritative_without_unselected_discovery()
    {
        var old=Manual(legacy:true,callbacks:false); Assert.Equal(0,S.Deserialize("<manual/>",Options(true),old)!.Id); Assert.Empty(old.RequiredConstructorParameters); var converter=new PresenceConverter();var options=Options(true);options.TypeInfoResolver=new PresenceThrowResolver();options.Converters.Add(converter);Assert.Same(converter.Failure,Assert.Throws<ApplicationException>(()=>S.Deserialize("<manual/>",options,old)));Assert.Equal(1,converter.Reads);
        var i=Manual(callbacks:false);var empty=new XmlTypeInfo<PresenceManual>("manual",null,i.Properties,"",null,null,null,null,null,a=>new((int)a[0]!, (string?)a[1]){Flag=(bool)a[2]!},i.ConstructorParameters,i.ConstructorParameterDefaults,[]);Assert.Equal(0,S.Deserialize("<manual/>",Options(true),empty)!.Id); Assert.Equal(2,i.RequiredConstructorParameters.Count);
        var child=new XmlPropertyInfo("Child",typeof(PresenceManual),o=>((PresenceParent)o).Child,(o,v)=>((PresenceParent)o).Child=(PresenceManual?)v);var parent=new XmlTypeInfo<PresenceParent>("parent",()=>new(),[child]);var resolver=new PresenceDictionaryResolver(parent,i);var nested=Options(true);nested.TypeInfoResolver=resolver;int before=PresenceManual.Created;Assert.Throws<XmlProcessingException>(()=>S.Deserialize<PresenceParent>("<parent><Child/></parent>",nested));Assert.Equal(before,PresenceManual.Created);
        var presentNested=S.Deserialize<PresenceParent>("<parent><Child><Id>5</Id><Name>ok</Name></Child></parent>",nested)!;Assert.Equal(before+1,PresenceManual.Created);Assert.Equal(5,presentNested.Child!.Id);Assert.Equal("ok",presentNested.Child.Name);
    }
    private sealed class PresenceManualContext(XmlTypeInfo info):XmlSerializerContext { protected override XmlSerializerOptions CreateGeneratedOptions()=>RequiredParameterPresenceTests.Options(true); public override XmlTypeInfo? GetTypeInfo(Type t)=>t==info.Type?info:null; }
    private sealed class PresenceThrowResolver:IXmlTypeInfoResolver {public XmlTypeInfo? GetTypeInfo(Type t)=>throw new Exception("unselected discovery");}
    private sealed class PresenceDictionaryResolver(params XmlTypeInfo[] infos):IXmlTypeInfoResolver {public XmlTypeInfo? GetTypeInfo(Type t)=>infos.SingleOrDefault(i=>i.Type==t);}
    private sealed class PresenceConverter:XmlConverter<PresenceManual> {public int Reads;public readonly ApplicationException Failure=new("opaque");public override PresenceManual Read(global::CoreXml.CoreXmlReader r,XmlSerializerOptions o){Reads++;throw Failure;}public override void Write(global::CoreXml.CoreXmlWriter w,PresenceManual v,XmlSerializerOptions o)=>throw new NotSupportedException();}
    private sealed class PresenceSource:Stream {public readonly IOException Failure=new("source");public bool Disposed;public override int Read(byte[] b,int o,int n)=>throw Failure;public override int Read(Span<byte>b)=>throw Failure;protected override void Dispose(bool d){Disposed=true;base.Dispose(d);}public override bool CanRead=>true;public override bool CanSeek=>false;public override bool CanWrite=>false;public override long Length=>throw new NotSupportedException();public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}public override void Flush()=>throw new NotSupportedException();public override long Seek(long o,SeekOrigin s)=>throw new NotSupportedException();public override void SetLength(long n)=>throw new NotSupportedException();public override void Write(byte[]b,int o,int n)=>throw new NotSupportedException();}
}

public sealed class PresenceManual:IDisposable
{
    public static int Created;public static string? Phase;public static PresenceManual? Last;public static readonly ApplicationException Failure=new("owned phase");
    public PresenceManual(int id,string? name){Id=id;Name=name;Interlocked.Increment(ref Created);Last=this;Hit("ctor");}public int Id{get;}public string? Name{get;}private bool flag;public bool Flag{get=>flag;init{Hit("flag");flag=value;}}private int plain;public int Value{get=>plain;set{Hit("value");plain=value;}}public List<string> Trace{get;}=[];public bool Disposed;public void Dispose()=>Disposed=true;public void Hit(string p){Trace.Add(p);if(string.Equals(Phase, p, StringComparison.Ordinal)) throw Failure;}
}
public sealed class PresenceParent {public PresenceManual? Child{get;set;}}
[XmlRoot("presence")]
public sealed class PresenceAuto:IXmlOnDeserializing,IXmlOnDeserialized
{
    public static int Created;public PresenceAuto(int id,string? name,bool enabled,int optional=5){Id=id;Name=name;Enabled=enabled;Optional=optional;Interlocked.Increment(ref Created);Trace.Add("ctor");}
    [XmlAttribute("id")]public int Id{get;}[XmlElement("wire",Namespace="urn:name"),XmlPropertyOrder(-1)]public string? Name{get;}[XmlAttribute("enabled")]public bool Enabled{get;}public int Optional{get;}private int seed=99;public int Seed{get=>seed;init{Trace.Add("seed");seed=value;}}private int one=99,two=99;public int One{get=>one;set{Trace.Add("one");one=value;}}public int Two{get=>two;set{Trace.Add("two");two=value;}}[XmlIgnore]public List<string> Trace{get;}=[];public void OnDeserializing(){Trace.Add("before");one=111;}public void OnDeserialized()=>Trace.Add("after");
}
public sealed class PresenceNoSets:IXmlOnDeserializing
{
    public static int Created;public PresenceNoSets(int id){Id=id;Created++;Trace.Add("ctor");}public int Id{get;}private string? name="seed";public required string? Name{get=>name;set{Trace.Add("name");name=value;}}private int flag=99;public int Flag{get=>flag;init{Trace.Add("flag");flag=value;}}[XmlIgnore]public List<string> Trace{get;}=[];public void OnDeserializing()=>Trace.Add("before");
}
public sealed class PresenceSets:IXmlOnDeserializing
{
    [System.Diagnostics.CodeAnalysis.SetsRequiredMembers]public PresenceSets(int id){Id=id;Trace.Add("ctor");}public int Id{get;}private string? name="seed";public required string? Name{get=>name;set{Trace.Add("name");name=value;}}private int plain=99;public int Plain{get=>plain;set{Trace.Add("plain");plain=value;}}[XmlIgnore]public List<string> Trace{get;}=[];public void OnDeserializing()=>Trace.Add("before");
}
public sealed class PresenceWhole(int id,string? name){public int Id{get;}=id;[XmlRequired]public string? Name{get;}=name;}
public sealed class PresenceOptionalZero(int id=0){public int Id{get;}=id;}
public sealed class PresenceOptionalNull(string? name=null){public string? Name{get;}=name;}
public sealed class PresenceOptionalFive([System.Runtime.InteropServices.Optional,System.Runtime.InteropServices.DefaultParameterValue(5)]int id){public int Id{get;}=id;}
public sealed class PresenceText(string? text){[XmlText]public string? Text{get;}=text;}
public sealed class PresenceNullableText(int? text){[XmlText]public int? Text{get;}=text;}
public sealed class PresenceAttribute(string? value){[XmlAttribute("value")]public string? Value{get;}=value;}
[XmlSourceGenerationOptions(RespectRequiredConstructorParameters=true)]
[XmlSerializable(typeof(PresenceAuto)),XmlSerializable(typeof(PresenceNoSets)),XmlSerializable(typeof(PresenceSets)),XmlSerializable(typeof(PresenceWhole)),XmlSerializable(typeof(PresenceText)),XmlSerializable(typeof(PresenceNullableText)),XmlSerializable(typeof(PresenceAttribute))]public partial class PresenceDefault:XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata,RespectRequiredConstructorParameters=true)]
[XmlSerializable(typeof(PresenceAuto)),XmlSerializable(typeof(PresenceNoSets)),XmlSerializable(typeof(PresenceSets)),XmlSerializable(typeof(PresenceWhole)),XmlSerializable(typeof(PresenceText)),XmlSerializable(typeof(PresenceNullableText)),XmlSerializable(typeof(PresenceAttribute))]public partial class PresenceMetadata:XmlSerializerContext;
[XmlSourceGenerationOptions(RespectRequiredConstructorParameters=false)][XmlSerializable(typeof(PresenceAuto))]public partial class PresenceFalse:XmlSerializerContext;
