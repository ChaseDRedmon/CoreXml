using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Xml;
using System.Xml.Linq;
using S=System.Text.Xml.XmlSerializer;
internal static class Program
{
    private static int assertions,passed;private static readonly List<(string Name,string Error)> failures=[];
    private static void Check(bool value){if(!value)throw new Exception("Assertion "+(assertions+1));assertions++;}
    private static void Case(string name,Action action){try{action();passed++;}catch(Exception e){failures.Add((name,e.ToString()));}}
    private static T Throws<T>(Action action)where T:Exception{try{action();}catch(T e) when (typeof(T) != typeof(XmlProcessingException) || e.GetType() == typeof(XmlProcessingException)){assertions++;return e;}throw new Exception("Expected "+typeof(T));}
    public static int Main(string[]args)
    {
        if(args.Length!=5)throw new ArgumentException("profile inputCore sha commit report");var version=typeof(S).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;if(Environment.Version.ToString()!="10.0.8"||Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(args[1])))!=args[2]||!version.EndsWith("+"+args[3],StringComparison.Ordinal))throw new Exception("Input/runtime mismatch");
        foreach(XmlSerializerContext context in new XmlSerializerContext[]{new DefaultContext(),new MetadataContext()})
        {
            string mode=context.GetType().Name;
            Case(mode+"-all-known-scalar-zeros",()=>{
                var p=new Scalars();string wire=S.Serialize(p,context);
                Check(wire=="<Scalars><Required>0</Required></Scalars>");
                Check(context.Options.DefaultIgnoreCondition==XmlIgnoreCondition.WhenWritingDefault);
                Check(context.Options.IsReadOnly);
                Check(context.GetTypeInfo(typeof(Scalars))!.Properties.Count==26);
                Check(XElement.Parse(wire).Elements().Count()==1);
                Check(S.Deserialize<Scalars>(wire,context)!.Required==0);
            });
            Case(mode+"-nondefault-memory-nullable-and-enum",()=>{
                var p=new OptionsPacket{Maybe=0,Memory=new byte[0],ReadOnlyMemory=new byte[0],Enum=Choice.One,Name="",Bytes=[]};
                var root=XElement.Parse(S.Serialize(p,context));
                Check(root.Element("Maybe")!.Value=="0");Check(root.Element("Memory")!=null);Check(root.Element("ReadOnlyMemory")!=null);
                Check(root.Element("Enum")!.Value=="One");Check(root.Element("Name")!=null);Check(root.Element("Bytes")!=null);
            });
            Case(mode+"-supplied-and-operation-options",()=>{
                var options=new XmlSerializerOptions{DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingNull};
                XmlSerializerContext c=context is DefaultContext?new DefaultContext(options):new MetadataContext(options);
                Check(ReferenceEquals(options,c.Options));Check(options.IsReadOnly);
                var value=new OptionsPacket();var root=XElement.Parse(S.Serialize(value,c));
                Check(root.Element("Zero")!.Value=="0");Check(root.Element("Memory")!=null);Check(root.Element("Name")==null);
                var never=new XmlSerializerOptions();Check(XElement.Parse(S.Serialize(value,never,context.GetTypeInfo(typeof(OptionsPacket))!)).Element("Name")!=null);
            });
            Case(mode+"-attribute-Text-and-required-nil",()=>{
                Check(S.Serialize(new Attributes(),context)=="<Attributes Required=\"0\" />");
                Check(S.Serialize(new TextValue(),context)=="<TextValue>0</TextValue>");
                var nil=XElement.Parse(S.Serialize(new RequiredReference(),context));
                Check((string?)nil.Element("Name")!.Attribute(XName.Get("nil","http://www.w3.org/2001/XMLSchema-instance"))=="true");
                Throws<XmlProcessingException>(()=>S.Serialize(new RequiredAttribute(),context));
                Throws<XmlProcessingException>(()=>S.Serialize(new NullText(),context));
                Check(S.Deserialize<TextValue>("<TextValue>0</TextValue>",context)!.Value==0);
            });
            Case(mode+"-reads-seeds-and-input-only-occurrence",()=>{
                Check(S.Deserialize<Seed>("<Seed/>",context)!.Value==37);
                Check(S.Deserialize<Seed>("<Seed><Value>0</Value></Seed>",context)!.Value==0);
                Check(S.Serialize(new Argument(0),context)=="<Argument />");
                var options=new XmlSerializerOptions{DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault,RespectRequiredConstructorParameters=true};
                var info=context.GetTypeInfo(typeof(Argument))!;Check(info.RequiredConstructorParameters.Count==1&&!info.Properties.Single().IsRequired);
                Throws<XmlProcessingException>(()=>S.Deserialize("<Argument/>",options,info));
                Check(((Argument)S.Deserialize("<Argument><Value>0</Value></Argument>",options,info)!).Value==0);
            });
            Case(mode+"-transports-and-owned-streams",()=>{
                var value=new OptionsPacket();const string wire="<OptionsPacket />";
                Check(S.Serialize(value,context)==wire);Check(Encoding.UTF8.GetString(S.SerializeToUtf8Bytes(value,context))==wire);
                using var output=new MemoryStream();S.Serialize(output,value,context);
                Check(output.CanWrite);Check(Encoding.UTF8.GetString(output.ToArray())==wire);
                using var input=new MemoryStream(Encoding.UTF8.GetBytes(wire));Check(S.Deserialize<OptionsPacket>(input,context)!=null);Check(input.CanRead);
            });
            Case(mode+"-configuration-and-copy-precedence",()=>{
                var copy=new XmlSerializerOptions(context.Options);Check(!copy.IsReadOnly&&copy.DefaultIgnoreCondition==XmlIgnoreCondition.WhenWritingDefault);
                Throws<InvalidOperationException>(()=>copy.IgnoreNullValues=true);Check(!copy.IgnoreNullValues);
                Check(Throws<ArgumentOutOfRangeException>(()=>copy.DefaultIgnoreCondition=(XmlIgnoreCondition)99).ParamName=="value");
                copy.MakeReadOnly();Throws<InvalidOperationException>(()=>copy.DefaultIgnoreCondition=(XmlIgnoreCondition)99);
                Check(context.Options.DefaultIgnoreCondition==XmlIgnoreCondition.WhenWritingDefault);
            });
            Case(mode+"-DTD-quota-and-nullability",()=>{
                Throws<XmlProcessingException>(()=>S.Deserialize<Seed>("<!DOCTYPE Seed [<!ENTITY x 'x'>]><Seed/>",context));
                var quota=new XmlSerializerOptions{DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault,MaxCharactersInDocument=5};
                Throws<XmlProcessingException>(()=>S.Deserialize("<Seed/>",quota,context.GetTypeInfo(typeof(Seed))!));
                var nrt=new XmlSerializerOptions{RespectNullableAnnotations=true,DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingNull};
                Check(S.Serialize(new Nonnull(),nrt,context.GetTypeInfo(typeof(Nonnull))!)=="<Nonnull />");
                Check(S.Deserialize<OptionsPacket>("<OptionsPacket><Name xmlns:i='http://www.w3.org/2001/XMLSchema-instance' i:nil='true'/></OptionsPacket>",context)!.Name==null);
                Check(new DefaultContext((XmlSerializerOptions?)null).Options.DefaultIgnoreCondition==XmlIgnoreCondition.WhenWritingDefault);
                Check(DefaultContext.Default.Options.DefaultIgnoreCondition==XmlIgnoreCondition.WhenWritingDefault);
            });
        }
        using var file=File.Create(args[4]);using var json=new Utf8JsonWriter(file,new JsonWriterOptions{Indented=true});json.WriteStartObject();json.WriteString("verdict",failures.Count==0?"PASS":"FAIL");json.WriteString("profile",args[0]);json.WriteString("runtime",Environment.Version.ToString());json.WriteString("inputCoreSha256",args[2]);json.WriteString("linkedCoreInformationalVersion",version);json.WriteBoolean("dynamicCodeSupported",RuntimeFeature.IsDynamicCodeSupported);json.WriteBoolean("dynamicCodeCompiled",RuntimeFeature.IsDynamicCodeCompiled);json.WriteNumber("passedCases",passed);json.WriteNumber("failedCases",failures.Count);json.WriteNumber("completedAssertions",assertions);json.WriteStartArray("failures");foreach(var f in failures){json.WriteStartObject();json.WriteString("name",f.Name);json.WriteString("error",f.Error);json.WriteEndObject();}json.WriteEndArray();json.WriteEndObject();json.Flush();return failures.Count==0?0:1;
    }
}
public enum Choice{Zero,One}
public sealed class Scalars
{
    public bool Boolean{get;set;}public char Character{get;set;}public byte Byte{get;set;}public sbyte SByte{get;set;}
    public short Int16{get;set;}public ushort UInt16{get;set;}public int Int32{get;set;}public uint UInt32{get;set;}
    public long Int64{get;set;}public ulong UInt64{get;set;}public Int128 Int128{get;set;}public UInt128 UInt128{get;set;}
    public float Single{get;set;}public double Double{get;set;}public decimal Decimal{get;set;}public Half Half{get;set;}
    public DateTime DateTime{get;set;}public DateTimeOffset DateTimeOffset{get;set;}public TimeSpan TimeSpan{get;set;}public Guid Guid{get;set;}
    public DateOnly DateOnly{get;set;}public TimeOnly TimeOnly{get;set;}public Memory<byte> Memory{get;set;}public ReadOnlyMemory<byte> ReadOnlyMemory{get;set;}
    public Choice Enum{get;set;}[XmlRequired]public int Required{get;set;}
}
public sealed class OptionsPacket{public int Zero{get;set;}public int? Maybe{get;set;}public Memory<byte> Memory{get;set;}public ReadOnlyMemory<byte> ReadOnlyMemory{get;set;}public Choice Enum{get;set;}public string? Name{get;set;}public byte[]? Bytes{get;set;}}
public sealed class Attributes{[XmlAttribute("Optional")]public int Optional{get;set;}[XmlAttribute("Required"),XmlRequired]public int Required{get;set;}}
public sealed class TextValue{[XmlText]public int Value{get;set;}}
public sealed class NullText{[XmlText]public string? Value{get;set;}}
public sealed class RequiredReference{[XmlRequired]public string? Name{get;set;}}
public sealed class RequiredAttribute{[XmlAttribute("Name"),XmlRequired]public string? Name{get;set;}}
public sealed class Seed{public int Value{get;set;}=37;}
public sealed class Argument(int value){public int Value{get;}=value;}
public sealed class Nonnull{public string Value{get;set;}=null!;}
[XmlSourceGenerationOptions(DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault)][XmlSerializable(typeof(Scalars))][XmlSerializable(typeof(OptionsPacket))][XmlSerializable(typeof(Attributes))][XmlSerializable(typeof(TextValue))][XmlSerializable(typeof(NullText))][XmlSerializable(typeof(RequiredReference))][XmlSerializable(typeof(RequiredAttribute))][XmlSerializable(typeof(Seed))][XmlSerializable(typeof(Argument))][XmlSerializable(typeof(Nonnull))]public partial class DefaultContext:XmlSerializerContext;
[XmlSourceGenerationOptions(GenerationMode=XmlSourceGenerationMode.Metadata,DefaultIgnoreCondition=XmlIgnoreCondition.WhenWritingDefault)][XmlSerializable(typeof(Scalars))][XmlSerializable(typeof(OptionsPacket))][XmlSerializable(typeof(Attributes))][XmlSerializable(typeof(TextValue))][XmlSerializable(typeof(NullText))][XmlSerializable(typeof(RequiredReference))][XmlSerializable(typeof(RequiredAttribute))][XmlSerializable(typeof(Seed))][XmlSerializable(typeof(Argument))][XmlSerializable(typeof(Nonnull))]public partial class MetadataContext:XmlSerializerContext;
