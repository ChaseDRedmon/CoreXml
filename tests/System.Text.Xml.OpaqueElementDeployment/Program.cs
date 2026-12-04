using System.Collections.Concurrent;using System.Reflection;using System.Runtime.CompilerServices;using System.Security.Cryptography;using System.Text;using System.Text.Json;using System.Text.Xml;using System.Text.Xml.Serialization;using System.Text.Xml.Serialization.Metadata;using System.Xml;using OpaqueDeployment;using S=System.Text.Xml.XmlSerializer;
[XmlSourceGenerationOptions(DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault)]
[XmlSerializable(typeof(Box))][XmlSerializable(typeof(RequiredBox))][XmlSerializable(typeof(ReadonlyBox))][XmlSerializable(typeof(Derived))][XmlSerializable(typeof(Graph))][XmlSerializable(typeof(Callbacks))][XmlSerializable(typeof(ImportedOpaque.Owner))]
public partial class DefaultContext:XmlSerializerContext{}
[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata,DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault)]
[XmlSerializable(typeof(Box))][XmlSerializable(typeof(RequiredBox))][XmlSerializable(typeof(ReadonlyBox))][XmlSerializable(typeof(Derived))][XmlSerializable(typeof(Graph))][XmlSerializable(typeof(Callbacks))][XmlSerializable(typeof(ImportedOpaque.Owner))]
public partial class MetadataContext:XmlSerializerContext{}
public static class Witness
{
 public static int Cases,Checks,Entries;static void Check(bool b){Checks++;if(!b)throw new Exception("Check "+Checks);}static void Case(Action a){Cases++;a();}static T Throws<T>(Action a)where T:Exception{try{a();}catch(T e) when (typeof(T) != typeof(XmlProcessingException) || e.GetType() == typeof(XmlProcessingException)){Check(true);return e;}throw new Exception("Expected "+typeof(T));}
 static XmlSerializerContext Context(bool metadata,XmlSerializerOptions? o=null)=>metadata?new MetadataContext(o):new DefaultContext(o);
 public static int Run()
 {
  Cases=Checks=Entries=0;
  foreach(bool metadata in new[]{false,true})
  {
   Case(()=>{Effects.Reset();var c=Context(metadata);var info=c.GetTypeInfo(typeof(Box))!;var p=info.Properties[0];Check(c.GetTypeInfo(typeof(Value))is null&&c.GetTypeInfo(typeof(ImportedOpaque.Token))is null);Check(p.PropertyType==typeof(Value)&&p.ShouldSerialize is null);Check(c.Options.DefaultIgnoreCondition==XmlIgnoreCondition.WhenWritingDefault);Check(Effects.Gets+Effects.Sets+Effects.Equalities+Effects.Ctors+Effects.Reads+Effects.Writes==0);});
   var definition=Context(metadata);
   foreach(var condition in new[]{XmlIgnoreCondition.Never,XmlIgnoreCondition.WhenWritingDefault,XmlIgnoreCondition.WhenWritingNull})foreach(bool registered in new[]{false,true})
   {
    var o=new XmlSerializerOptions{DefaultIgnoreCondition=condition};if(registered)o.Converters.Add(new ValueConverter());var c=Context(metadata,o);
    foreach(int n in new[]{0,7,9})foreach(int shape in new[]{0,1,2,3,4})Case(()=>
    {
     object value=shape switch{0=>Box.Make(n),1=>RequiredBox.Make(n),2=>ReadonlyBox.Make(n),3=>new Derived{Value=Value.Make(n)},_=>new Graph{Child=new(){Value=Value.Make(n)}}};var info=definition.GetTypeInfo(value.GetType())!;Effects.Reset();Entries++;
     if(!registered){Throws<NotSupportedException>(()=>S.Serialize(value,o,info));Check(Effects.Equalities+Effects.Ctors+Effects.Writes+Effects.Reads==0);return;}
     bool compare=condition==XmlIgnoreCondition.WhenWritingDefault&&shape!=1;bool omit=compare&&n==7;string expected=shape==4?(omit?"<n><Child /></n>":"<n><Child><Value>"+n+"</Value></Child></n>"):(omit?"<n />":"<n><Value>"+n+"</Value></n>");
     Check(S.Serialize(value,o,info)==expected);Check(Effects.Equalities==(compare?1:0)&&Effects.Writes==(omit?0:1)&&Effects.Ctors+Effects.Reads==0);Check(Effects.Gets==(shape<3?1:0));
    });
    Case(()=>{Effects.Reset();Entries++;if(registered){Check(S.Deserialize<Box>("<n><Value>9</Value></n>",c)!.Value.N==9);Check(Effects.Reads==1&&Effects.Sets==1&&Effects.Equalities+Effects.Writes==0);}else{Throws<NotSupportedException>(()=>S.Deserialize<Box>("<n><Value>9</Value></n>",c));Check(Effects.Reads+Effects.Ctors+Effects.Equalities==0);}});
    Case(()=>{Effects.Reset();Entries++;Check(S.Deserialize<Box>("<n/>",c)!.Value.N==0);Check(Effects.Reads+Effects.Ctors+Effects.Equalities==0);});
    Case(()=>{Effects.Reset();Entries++;Throws<XmlProcessingException>(()=>S.Deserialize<RequiredBox>("<n/>",c));Check(Effects.Reads+Effects.Ctors+Effects.Equalities==0);});
    Case(()=>{Effects.Reset();Entries++;Throws<XmlProcessingException>(()=>S.Deserialize<Box>("<n><Value xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'/></n>",c));Check(Effects.Reads+Effects.Ctors+Effects.Equalities==0);});
    Case(()=>{Effects.Reset();Entries++;Throws<XmlProcessingException>(()=>S.Deserialize<Box>("<!DOCTYPE n [<!ENTITY x 'x'>]><n/>",c));Check(Effects.Reads+Effects.Ctors+Effects.Equalities==0);});
    if(registered)
    {
     Case(()=>{Effects.Reset();Entries++;Throws<XmlProcessingException>(()=>S.Deserialize<Box>("<n><Value>7</Value><Value>9</Value></n>",c));Check(Effects.Reads==1&&Effects.Sets==1&&Effects.Equalities==0);});
     Case(()=>{Effects.Reset();Entries++;Throws<NotSupportedException>(()=>S.Deserialize<ReadonlyBox>("<n><Value>9</Value></n>",c));Check(Effects.Reads==1&&Effects.Sets==0&&Effects.Equalities==0);});
    }
   }
   Case(()=>{var first=new ValueConverter("first");var second=new ValueConverter("second");var o=new XmlSerializerOptions{DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault};o.Converters.Add(first);o.Converters.Add(second);var info=definition.GetTypeInfo(typeof(Box))!;var v=Box.Make(9);Effects.Reset();Entries++;Check(S.Serialize(v,o,info)=="<n><Value>first</Value></n>");Check(first.Writes==1&&second.Writes==0&&Effects.Equalities==1);var copy=new XmlSerializerOptions(o);copy.Converters.Clear();Effects.Reset();Entries++;Throws<NotSupportedException>(()=>S.Serialize(v,copy,info));Check(Effects.Equalities+Effects.Writes==0);});
   Case(()=>{var o=new XmlSerializerOptions{DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault};o.Converters.Add(new ValueConverter());var c=Context(metadata,o);var v=Box.Make(7);Effects.Reset();Effects.EqualityFault=true;Entries++;Check(ReferenceEquals(Throws<ApplicationException>(()=>S.Serialize(v,c)),Effects.Fault));Check(Effects.Equalities==1&&Effects.Writes==0);Effects.Reset();});
   Case(()=>{var fault=new ApplicationException("owned converter");var converter=new ValueConverter(){Failure=fault};var o=new XmlSerializerOptions{DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault};o.Converters.Add(converter);var c=Context(metadata,o);var v=Box.Make(9);Effects.Reset();Entries++;Check(ReferenceEquals(Throws<ApplicationException>(()=>S.Serialize(v,c)),fault));Check(Effects.Equalities==1&&Effects.Writes==1);});
   Case(()=>{var o=new XmlSerializerOptions();o.Converters.Add(new ValueConverter(){RecordTrace=true});var c=Context(metadata,o);var v=new Callbacks{Value=Value.Make(9)};Effects.Reset();Entries++;Check(S.Serialize(v,c)=="<n><Value>9</Value></n>");Check(Effects.Trace.SequenceEqual(new[]{"beforeW","write","afterW"}));Effects.Reset();Entries++;Check(S.Deserialize<Callbacks>("<n><Value>9</Value></n>",c)!.Value.N==9);Check(Effects.Trace.SequenceEqual(new[]{"beforeR","read","afterR"})&&Effects.Equalities==0);});
   Case(()=>{var o=new XmlSerializerOptions{DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault};o.Converters.Add(new ImportedOpaque.Converter());var c=Context(metadata,o);ImportedOpaque.Token.Equalities=ImportedOpaque.Converter.Reads=ImportedOpaque.Converter.Writes=0;Entries++;Check(S.Serialize(new ImportedOpaque.Owner{Value=new(){N=7}},c)=="<n />");Check(ImportedOpaque.Token.Equalities==1&&ImportedOpaque.Converter.Writes==0);Entries++;Check(S.Deserialize<ImportedOpaque.Owner>("<n><Value>9</Value></n>",c)!.Value.N==9);Check(ImportedOpaque.Converter.Reads==1&&ImportedOpaque.Token.Equalities==1);});
   Case(()=>{var o=new XmlSerializerOptions{DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault};o.Converters.Add(new ValueConverter());var c=Context(metadata,o);var v=Box.Make(7);Effects.Reset();Entries++;Check(Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(v,c))=="<n />");using var stream=new MemoryStream();Entries++;S.Serialize(stream,v,c);Check(stream.CanWrite&&Encoding.UTF8.GetString(stream.ToArray())=="<n />");using var source=new MemoryStream(Encoding.UTF8.GetBytes("<n><Value>9</Value></n>"));Entries++;Check(S.Deserialize<Box>(source,c)!.Value.N==9&&source.CanRead);});
   Case(()=>{var o=new XmlSerializerOptions();o.MaxCharactersInDocument=3;var c=Context(metadata,o);Entries++;Throws<XmlProcessingException>(()=>S.Deserialize<Box>("<n/>",c));});
   Case(()=>{var o=new XmlSerializerOptions{DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault};o.Converters.Add(new ValueConverter());var c=Context(metadata,o);var rows=new ConcurrentBag<string>();Effects.Reset();Parallel.For(0,16,n=>rows.Add(S.Serialize(Box.Make(n),c)));Entries+=16;Check(rows.Count==16&&rows.Count(x=>x=="<n />")==1);Check(o.IsReadOnly);});
  }
  return Checks;
 }
 public static void Main(string[]a)
 {
  if(a.Length!=5||Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(a[1])))!=a[2])throw new Exception("Core input");var linked=typeof(XmlSerializerOptions).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;if(!linked.EndsWith("+"+a[3],StringComparison.Ordinal))throw new Exception("Core head");Run();using var f=File.Create(a[4]);using var j=new Utf8JsonWriter(f);j.WriteStartObject();j.WriteString("profile",a[0]);j.WriteString("runtime",Environment.Version.ToString());j.WriteString("inputCoreSha256",a[2]);j.WriteString("linkedCoreInformationalVersion",linked);j.WriteBoolean("dynamicCodeSupported",RuntimeFeature.IsDynamicCodeSupported);j.WriteBoolean("dynamicCodeCompiled",RuntimeFeature.IsDynamicCodeCompiled);j.WriteNumber("passedCases",Cases);j.WriteNumber("failedCases",0);j.WriteNumber("completedAssertions",Checks);j.WriteNumber("serializerEntries",Entries);j.WriteString("scope","ActualPACKAGEDchangedanalyzergeneratesDefault-Metadatasource+PEopaqueElementcontexts;no staticresearchg.cs;oldmetadata/Coreconverterfallback;boundedonly/notgeneralAOT-cleanlinker-preservation");j.WriteEndObject();Console.WriteLine($"integrated opaque Element: {Cases} cases/{Checks} checks/{Entries} serializerentries");
 }
}
