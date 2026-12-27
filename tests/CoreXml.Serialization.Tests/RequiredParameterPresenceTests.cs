using System.Collections.Concurrent;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using System.Xml;
using S = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

[NonParallelizable]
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
        stream.CanRead.ShouldBeTrue(); return value.ShouldBeOfType<PresenceManual>();
    }
    [Test]
    public void Required_subset_is_exact_owned_ordered_readonly_and_bounded_without_model_delegate_probes()
    {
        int probes=0; var id=new XmlPropertyInfo("Id",typeof(int),_=>{probes++;throw new Exception();},null); var name=new XmlPropertyInfo("Name",typeof(string),_=>{probes++;throw new Exception();},null); var ordinary=new XmlPropertyInfo("Value",typeof(int),_=>{probes++;throw new Exception();},(_,_)=>probes++);
        XmlTypeInfo Build(IEnumerable<XmlPropertyInfo> required) => new(typeof(PresenceManual),"manual",null,[id,name,ordinary],"",null,null,null,null,null,_=>{probes++;throw new Exception();},[id,name],[0,null],required);
        var input=new[]{name,id}; var info=Build(input); input[0]=ordinary; info.RequiredConstructorParameters.ShouldBe(new[]{name,id}); info.ConstructorParameters[0].ShouldBeSameAs(id); typeof(XmlTypeInfo).GetProperty(nameof(XmlTypeInfo.RequiredConstructorParameters))!.CanWrite.ShouldBeFalse();
        var view=info.RequiredConstructorParameters.ShouldBeAssignableTo<IList<XmlPropertyInfo>>(); ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(()=>view[0]=id); Build([]).RequiredConstructorParameters.ShouldBeEmpty();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentNullException>(()=>Build(null!)).ParamName.ShouldBe("requiredConstructorParameters");
        foreach(var invalid in new XmlPropertyInfo[][]{[null!],[id,id],[ordinary],[new("Id",typeof(int),_=>0,null)]}) ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(()=>Build(invalid)).ParamName.ShouldBe("requiredConstructorParameters");
        int moves=0; IEnumerable<XmlPropertyInfo> Endless(){while(true){if(++moves>33)throw new Exception("unbounded");yield return id;}} ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(()=>Build(Endless())); moves.ShouldBe(33); probes.ShouldBe(0);
        var all=Enumerable.Range(0,32).Select(i=>new XmlPropertyInfo("P"+i,typeof(int),_=>0,null)).ToArray(); var maximum=new XmlTypeInfo<PresenceManual>("manual",null,all,"",null,null,null,null,null,_=>new(0,null),all,Enumerable.Repeat<object?>(0,32),all); maximum.RequiredConstructorParameters.Count.ShouldBe(32);
        Manual(legacy:true).RequiredConstructorParameters.ShouldBeEmpty(); new XmlTypeInfo<PresenceManual>("manual",null,[]).RequiredConstructorParameters.ShouldBeEmpty();
        var typed=Manual(); var untyped=new XmlTypeInfo(typed.Type,"manual",null,typed.Properties,"",null,null,null,null,null,typed.CreateObjectWithArgs!,typed.ConstructorParameters,typed.ConstructorParameterDefaults,typed.RequiredConstructorParameters); untyped.RequiredConstructorParameters.ShouldBe(typed.RequiredConstructorParameters); untyped.RequiredConstructorParameters.ShouldAllMatch(p=>untyped.ConstructorParameters.ShouldContain(p));
    }
    [Test]
    public void Option_defaults_copy_freeze_and_contrary_operation_settings_do_not_bind_metadata_to_an_owner()
    {
        new XmlSerializerOptions().RespectRequiredConstructorParameters.ShouldBeFalse(); new XmlSourceGenerationOptionsAttribute().RespectRequiredConstructorParameters.ShouldBeFalse(); XmlSerializerOptions.Default.RespectRequiredConstructorParameters.ShouldBeFalse();
        var info=Manual(); var owner=new PresenceManualContext(info); owner.Options.RespectRequiredConstructorParameters.ShouldBeTrue(); owner.Options.TypeInfoResolver.ShouldBeSameAs(owner); owner.Options.IsReadOnly.ShouldBeTrue(); ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(()=>owner.Options.RespectRequiredConstructorParameters=true);
        var copy=new XmlSerializerOptions(owner.Options); copy.RespectRequiredConstructorParameters.ShouldBeTrue(); copy.IsReadOnly.ShouldBeFalse(); copy.RespectRequiredConstructorParameters=false; owner.Options.RespectRequiredConstructorParameters.ShouldBeTrue(); copy.TypeInfoResolver.ShouldBeSameAs(owner);
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize<PresenceManual>("<manual/>",owner)); S.Deserialize<PresenceManual>("<manual/>",copy)!.Id.ShouldBe(0); info.RequiredConstructorParameters.Count.ShouldBe(2); info.Properties.ShouldAllMatch(p=>p.IsRequired.ShouldBeFalse());
        copy.MakeReadOnly(); ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(()=>copy.RespectRequiredConstructorParameters=false); copy.RespectRequiredConstructorParameters.ShouldBeFalse();
        foreach(XmlSerializerContext c in new XmlSerializerContext[]{new PresenceDefault(),new PresenceMetadata()}) { c.Options.RespectRequiredConstructorParameters.ShouldBeTrue(); var actual=Options(false); actual.TypeInfoResolver=c; S.Deserialize<PresenceAuto>("<presence/>",actual)!.Id.ShouldBe(0); c.Options.RespectRequiredConstructorParameters.ShouldBeTrue(); }
        var supplied=Options(false); var suppliedContext=new PresenceDefault(supplied); suppliedContext.Options.ShouldBeSameAs(supplied); suppliedContext.Options.RespectRequiredConstructorParameters.ShouldBeFalse(); supplied.IsReadOnly.ShouldBeTrue();
        var falseContext=new PresenceFalse(); falseContext.Options.RespectRequiredConstructorParameters.ShouldBeFalse(); var explicitTrue=Options(true); explicitTrue.TypeInfoResolver=falseContext; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize<PresenceAuto>("<presence/>",explicitTrue));
    }
    [Test]
    public void Eight_public_metadata_transports_use_presence_not_zero_null_or_logical_slot_count_and_keep_legacy_authority()
    {
        PresenceManual.Phase=null; var info=Manual();
        for(int route=0;route<8;route++) { int before=PresenceManual.Created; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>Read(route,"<manual><Id>0</Id></manual>",Options(true),info)); PresenceManual.Created.ShouldBe(before); var p=Read(route,ManualWire,Options(true),info); p.Id.ShouldBe(0); p.Name.ShouldBeNull(); p.Flag.ShouldBeFalse(); p.Value.ShouldBe(2); NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(new[]{"ctor","flag","before","value","after"}).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); var missing=Read(route,"<manual/>",Options(false),info); missing.Id.ShouldBe(0); missing.Name.ShouldBeNull(); missing.Flag.ShouldBeFalse(); NUnit.Framework.Assert.That(missing.Trace, Is.EqualTo(new[]{"ctor","flag","before","after"}).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); Read(route,"<manual/>",Options(true),Manual(legacy:true)).Id.ShouldBe(0); }
        var m=Members(); ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(()=>new XmlTypeInfo<PresenceManual>("manual",null,m,"",null,null,null,null,null,a=>new((int)a[0]!,null){Flag=(bool)a[1]!},[m[0],m[2]],[3,false],[m[2]])); var initializerRequired=new XmlTypeInfo<PresenceManual>("manual",null,m,"",null,null,null,null,null,a=>new((int)a[0]!, (string?)a[1]){Flag=(bool)a[2]!},m.Take(3),[3,null,false],[m[2]]); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize("<manual/>",Options(true),initializerRequired)); S.Deserialize("<manual><Flag>false</Flag></manual>",Options(true),initializerRequired)!.Flag.ShouldBeFalse();
    }
    [Test]
    public void Automatic_reflection_Default_Metadata_declare_only_real_nondefaulted_prefix_and_preserve_initializer_and_hook_phases()
    {
        foreach(var info in AutoDefinitions()) {
            NUnit.Framework.Assert.That(info.RequiredConstructorParameters.Select(p=>p.Name), Is.EqualTo(new[]{"id","wire","enabled"}).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); NUnit.Framework.Assert.That(info.ConstructorParameters.Select(p=>p.Name), Is.EqualTo(new[]{"id","wire","enabled","Optional","Seed"}).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); info.ConstructorParameterDefaults.ShouldBe(new object?[]{0,null,false,5,0}); info.Properties.ShouldAllMatch(p=>p.IsRequired.ShouldBeFalse()); info.RequiredConstructorParameters.ShouldAllMatch(p=>info.ConstructorParameters.ShouldContain(p)); int before=PresenceAuto.Created;
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize("<presence/>",Options(true),info)); PresenceAuto.Created.ShouldBe(before); var p=S.Deserialize(AutoWire,Options(true),info).ShouldBeOfType<PresenceAuto>(); p.Id.ShouldBe(0); p.Name.ShouldBeNull(); p.Enabled.ShouldBeFalse(); p.Optional.ShouldBe(5); p.Seed.ShouldBe(0); p.One.ShouldBe(1); p.Two.ShouldBe(2); NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(new[]{"ctor","seed","before","two","one","after"}).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); var missing=S.Deserialize("<presence/>",Options(false),info).ShouldBeOfType<PresenceAuto>(); missing.Optional.ShouldBe(5); missing.Seed.ShouldBe(0); missing.One.ShouldBe(111); missing.Two.ShouldBe(99);
        }
        foreach(var type in new[]{typeof(PresenceOptionalZero),typeof(PresenceOptionalNull),typeof(PresenceOptionalFive)}) { var i=ReflectionXmlTypeInfoResolver.Instance.GetTypeInfo(type)!; i.RequiredConstructorParameters.ShouldBeEmpty(); S.Deserialize("<"+i.RootName.Name+"/>",Options(true),i).ShouldNotBeNull(); }
    }
    [Test]
    public void NoSets_required_SET_and_optional_INIT_suffixes_are_not_parameter_requirements_and_Sets_does_not_waive_real_parameters()
    {
        foreach(XmlSerializerContext c in new XmlSerializerContext[]{new PresenceDefault(),new PresenceMetadata()}) {
            var i=c.GetTypeInfo(typeof(PresenceNoSets))!; i.RequiredConstructorParameters.ShouldHaveSingleItem().Name.ShouldBe("Id"); i.ConstructorParameters.Count.ShouldBe(3); i.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsRequired.ShouldBeTrue(); i.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).Set.ShouldNotBeNull(); int before=PresenceNoSets.Created;
            ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize<PresenceNoSets>("<PresenceNoSets><Name>x</Name></PresenceNoSets>",c)); PresenceNoSets.Created.ShouldBe(before); var p=S.Deserialize<PresenceNoSets>("<PresenceNoSets><Id>0</Id><Name xmlns:i='"+Xsi+"' i:nil='true'/></PresenceNoSets>",c)!; p.Id.ShouldBe(0); p.Name.ShouldBeNull(); p.Flag.ShouldBe(0); NUnit.Framework.Assert.That(p.Trace, Is.EqualTo(new[]{"ctor","flag","name","before"}).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
            var falseOptions=Options(false); falseOptions.TypeInfoResolver=c; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize<PresenceNoSets>("<PresenceNoSets/>",falseOptions)); S.Deserialize<PresenceNoSets>("<PresenceNoSets><Name>x</Name></PresenceNoSets>",falseOptions)!.Id.ShouldBe(0);
            var sets=c.GetTypeInfo(typeof(PresenceSets))!; sets.RequiredConstructorParameters.ShouldHaveSingleItem().Name.ShouldBe("Id"); sets.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsRequired.ShouldBeFalse(); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize<PresenceSets>("<PresenceSets/>",c)); var ordinary=S.Deserialize<PresenceSets>("<PresenceSets><Id>0</Id><Plain>2</Plain><Name>x</Name></PresenceSets>",c)!; NUnit.Framework.Assert.That(ordinary.Trace, Is.EqualTo(new[]{"ctor","before","plain","name"}).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal)); S.Deserialize<PresenceSets>("<PresenceSets/>",falseOptions)!.Name.ShouldBe("seed");
            var whole=c.GetTypeInfo(typeof(PresenceWhole))!; whole.Properties.Single(p=> string.Equals(p.Name, "Name", StringComparison.Ordinal)).IsRequired.ShouldBeTrue(); foreach(bool flag in new[]{false,true}) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize("<PresenceWhole/>",Options(flag),whole)).Message.ShouldContain("Name",Shouldly.Case.Sensitive);
        }
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(()=>S.Deserialize<PresenceNoSets>("<PresenceNoSets/>",Options(true)));
    }
    [Test]
    public void Text_empty_and_nullable_nil_namespace_case_duplicate_unknown_security_and_source_guards_keep_existing_precedence()
    {
        foreach(var info in AutoDefinitions()) {
            int before=PresenceAuto.Created; foreach(string bad in new[]{"<presence id='0' enabled='false'><wire/></presence>",AutoWire.Replace("</presence>","<One>3</One></presence>"),"<!DOCTYPE presence [<!ENTITY x 'x'>]>"+AutoWire}) ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize(bad,Options(true),info)); foreach(string bad in new[]{AutoWire.Replace("id='0'","id='bad'"),AutoWire.Replace("enabled='false'","enabled=''" )}) ShouldlyTestExtensions.ShouldThrowExact<FormatException>(()=>S.Deserialize(bad,Options(true),info)); PresenceAuto.Created.ShouldBe(before);
            var disallow=Options(true); disallow.UnmappedMemberHandling=XmlUnmappedMemberHandling.Disallow; ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize(AutoWire.Replace("</presence>","<unknown/></presence>"),disallow,info)); var quota=Options(true);quota.MaxCharactersInDocument=10;ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize(AutoWire,quota,info)); PresenceAuto.Created.ShouldBe(before);
            var fold=Options(true);fold.PropertyNameCaseInsensitive=true; S.Deserialize(AutoWire.Replace("id='0'","ID='0'").Replace(":wire",":WIRE"),fold,info).ShouldBeOfType<PresenceAuto>().Id.ShouldBe(0); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize(AutoWire.Replace("id='0'","ID='0'"),Options(true),info)); S.Deserialize("<presence xmlns:i='"+Xsi+"' i:nil='true'/>",Options(true),info).ShouldBeNull();
        }
        foreach(XmlSerializerContext c in new XmlSerializerContext[]{new PresenceDefault(),new PresenceMetadata()}) { S.Deserialize<PresenceText>("<PresenceText/>",c)!.Text.ShouldBe(""); S.Deserialize<PresenceNullableText>("<PresenceNullableText/>",c)!.Text.ShouldBeNull(); S.Deserialize<PresenceNullableText>("<PresenceNullableText>0</PresenceNullableText>",c)!.Text.ShouldBe(0); S.Deserialize<PresenceAttribute>("<PresenceAttribute value=''/>",c)!.Value.ShouldBe(""); ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize<PresenceAttribute>("<PresenceAttribute/>",c)); }
        using var source=new PresenceSource(); ShouldlyTestExtensions.ShouldThrowExact<IOException>(()=>S.Deserialize(source,Options(true),Manual())).ShouldBeSameAs(source.Failure); source.Disposed.ShouldBeFalse();
    }
    [Test]
    public void Owned_phase_faults_and_escaping_arrays_are_not_retried_rolled_back_cleared_or_reused_under_concurrent_reads()
    {
        var arrays=new ConcurrentBag<object?[]>(); var info=Manual(arrays);
        try { foreach(string phase in new[]{"ctor","flag","before","value","after"}) { PresenceManual.Phase=phase; int before=PresenceManual.Created; ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(()=>S.Deserialize(ManualWire,Options(true),info)).ShouldBeSameAs(PresenceManual.Failure); PresenceManual.Created.ShouldBe(before+1); PresenceManual.Last!.Trace.Last().ShouldBe(phase); PresenceManual.Last.Disposed.ShouldBeFalse(); } } finally {PresenceManual.Phase=null;}
        var options=Options(true); Parallel.For(0,16,_=>{var p=S.Deserialize(ManualWire,options,info)!;p.Value.ShouldBe(2);p.Name.ShouldBeNull();}); arrays.Count.ShouldBe(21);arrays.Distinct(ReferenceEqualityComparer.Instance).Count().ShouldBe(21);arrays.ShouldAllMatch(a=>a.ShouldBe(new object?[]{0,null,false}));
        int entered=0;var m=Members();var owned=new XmlTypeInfo<PresenceManual>("manual",null,m,"",null,null,null,null,null,_=>{entered++;throw PresenceManual.Failure;},m.Take(3),[0,null,false],m.Take(2));ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize("<manual/>",Options(true),owned));entered.ShouldBe(0);ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(()=>S.Deserialize(ManualWire,Options(true),owned)).ShouldBeSameAs(PresenceManual.Failure);entered.ShouldBe(1);
    }
    [Test]
    public void Constructor_presence_is_input_only_and_never_promotes_whole_required_output_or_nullable_annotations()
    {
        foreach(var info in AutoDefinitions()) { var p=S.Deserialize(AutoWire,Options(true),info).ShouldBeOfType<PresenceAuto>();var o=Options(true);o.IgnoreNullValues=true;string xml=S.Serialize(p,o,info);xml.ShouldNotContain("wire",Shouldly.Case.Sensitive);info.Properties.ShouldAllMatch(m=>m.IsRequired.ShouldBeFalse());ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize(xml,Options(true),info)); }
        var manual=Manual();var value=S.Deserialize(ManualWire,Options(true),manual)!;var options=Options(true);options.IgnoreNullValues=true;S.Serialize(value,options,manual).ShouldBe("<manual><Id>0</Id><Flag>false</Flag><Value>2</Value></manual>");
        var m=Members();var suppressed=new XmlPropertyInfo("Name",typeof(string),o=>((PresenceManual)o).Name,null,XmlMemberKind.Element,"",false,0,(_,_)=>false);m[1]=suppressed;var predicate=new XmlTypeInfo<PresenceManual>("manual",null,m,"",null,null,null,null,null,a=>new((int)a[0]!, (string?)a[1]){Flag=(bool)a[2]!},m.Take(3),[0,null,false],[m[1]]);S.Serialize(new PresenceManual(0,"x"),Options(true),predicate).ShouldNotContain("Name",Shouldly.Case.Sensitive);
        foreach(XmlSerializerContext c in new XmlSerializerContext[]{new PresenceDefault(),new PresenceMetadata()}) { var whole=S.Deserialize<PresenceWhole>("<PresenceWhole><Id>0</Id><Name xmlns:i='"+Xsi+"' i:nil='true'/></PresenceWhole>",c)!;S.Serialize(whole,options,c.GetTypeInfo(typeof(PresenceWhole))!).ShouldContain("nil=\"true\"",Shouldly.Case.Sensitive); }
    }
    [Test]
    public void Explicit_legacy_factory_and_opaque_converter_remain_authoritative_without_unselected_discovery()
    {
        var old=Manual(legacy:true,callbacks:false); S.Deserialize("<manual/>",Options(true),old)!.Id.ShouldBe(0); old.RequiredConstructorParameters.ShouldBeEmpty(); var converter=new PresenceConverter();var options=Options(true);options.TypeInfoResolver=new PresenceThrowResolver();options.Converters.Add(converter);ShouldlyTestExtensions.ShouldThrowExact<ApplicationException>(()=>S.Deserialize("<manual/>",options,old)).ShouldBeSameAs(converter.Failure);converter.Reads.ShouldBe(1);
        var i=Manual(callbacks:false);var empty=new XmlTypeInfo<PresenceManual>("manual",null,i.Properties,"",null,null,null,null,null,a=>new((int)a[0]!, (string?)a[1]){Flag=(bool)a[2]!},i.ConstructorParameters,i.ConstructorParameterDefaults,[]);S.Deserialize("<manual/>",Options(true),empty)!.Id.ShouldBe(0); i.RequiredConstructorParameters.Count.ShouldBe(2);
        var child=new XmlPropertyInfo("Child",typeof(PresenceManual),o=>((PresenceParent)o).Child,(o,v)=>((PresenceParent)o).Child=(PresenceManual?)v);var parent=new XmlTypeInfo<PresenceParent>("parent",()=>new(),[child]);var resolver=new PresenceDictionaryResolver(parent,i);var nested=Options(true);nested.TypeInfoResolver=resolver;int before=PresenceManual.Created;ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(()=>S.Deserialize<PresenceParent>("<parent><Child/></parent>",nested));PresenceManual.Created.ShouldBe(before);
        var presentNested=S.Deserialize<PresenceParent>("<parent><Child><Id>5</Id><Name>ok</Name></Child></parent>",nested)!;PresenceManual.Created.ShouldBe(before+1);presentNested.Child!.Id.ShouldBe(5);presentNested.Child.Name.ShouldBe("ok");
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
[XmlSerializable(typeof(PresenceAuto)), XmlSerializable(typeof(PresenceNoSets)), XmlSerializable(typeof(PresenceSets)), XmlSerializable(typeof(PresenceWhole)), XmlSerializable(typeof(PresenceText)), XmlSerializable(typeof(PresenceNullableText)), XmlSerializable(typeof(PresenceAttribute))]public partial class PresenceDefault:XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata,RespectRequiredConstructorParameters=true)]
[XmlSerializable(typeof(PresenceAuto)), XmlSerializable(typeof(PresenceNoSets)), XmlSerializable(typeof(PresenceSets)), XmlSerializable(typeof(PresenceWhole)), XmlSerializable(typeof(PresenceText)), XmlSerializable(typeof(PresenceNullableText)), XmlSerializable(typeof(PresenceAttribute))]public partial class PresenceMetadata:XmlSerializerContext;
[XmlSourceGenerationOptions(RespectRequiredConstructorParameters=false)][XmlSerializable(typeof(PresenceAuto))]public partial class PresenceFalse:XmlSerializerContext;
