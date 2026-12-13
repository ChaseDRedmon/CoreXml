using System.Buffers;
using System.Diagnostics;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.AspNetCore;
using System.Text.Xml.CoreWCF;
using System.Text.Xml.Serialization;
using System.Xml;
using CoreWCF.Channels;
using Microsoft.AspNetCore.Mvc.Formatters;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Http;
using Probe;
using S = System.Text.Xml.XmlSerializer;

static void Check(bool value) { if (!value) throw new Exception("validation failed"); }
static void Run(string name, Action op, int count=2000)
{
    for (int i=0;i<Math.Min(count,500);i++) op();
    double[] ns=new double[7], bytes=new double[7];
    for(int j=0;j<7;j++)
    {
        long start=GC.GetAllocatedBytesForCurrentThread(), time=Stopwatch.GetTimestamp();
        for (int i=0;i<count;i++) op();
        ns[j]=Stopwatch.GetElapsedTime(time).TotalNanoseconds/count;
        bytes[j]=(double)(GC.GetAllocatedBytesForCurrentThread()-start)/count;
    }
    Console.WriteLine($"{name} {ns.Order().ElementAt(3):F2} {bytes.Order().ElementAt(3):F2} {string.Join(',',ns.Select(x=>x.ToString("F1")))}");
}
Console.WriteLine($"Runtime {Environment.Version} {Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(typeof(S).Assembly.Location)))}");
XmlSerializerOptions o = new();
var model = new Model{ Child=new Leaf{Id=15} };
var contract=o.GetTypeInfo(typeof(Model));
Run("Options",()=>GC.KeepAlive(new XmlSerializerOptions()),100000);
Run("Copy",()=>GC.KeepAlive(new XmlSerializerOptions(o)),20000);
Run("Cached",()=>Check(ReferenceEquals(contract,o.GetTypeInfo(typeof(Model)))),100000);
var scalar=S.Serialize(12,o); Check(S.Deserialize<int>(scalar,o)==12);
Run("FreshScalar",()=>Check(S.Serialize(12,new XmlSerializerOptions())==scalar));
var map=Enumerable.Range(0,32).ToDictionary(i=>"XMLHttpValue Name"+i); var named=new XmlSerializerOptions{DictionaryKeyPolicy=XmlNamingPolicy.SnakeCaseLower};
var original=S.Serialize(map,named); Check(original.Contains("xml_http_value_name12"));
Run("Map",()=>Check(S.Serialize(map,named)==original),500);
foreach(var size in new int[]{24,128,129,4096}) { string key=string.Concat(Enumerable.Repeat("abCDxy",size/6)) + new string((char)97,size%6); var expected=System.Text.Json.JsonNamingPolicy.SnakeCaseLower.ConvertName(key); Run("Name"+size,()=>Check(XmlNamingPolicy.SnakeCaseLower.ConvertName(key)==expected),size==4096?500:20000); }
void Round<T>(T value,string name) {
    var xml=S.Serialize(value,o);
    Run(name,()=>{ string r=S.Serialize(value,o); Check(r==xml && Equals(S.Deserialize<T>(r,o),value)); });
}
Round(new Drawing(Shape.NewCircle(17),3),"Drawing");
Round(Shape.Point,"Point");
Round(Pair.NewTwo(1,2),"Struct");
Round(Expr.NewAdd(Expr.NewVal(1),Expr.NewVal(2)),"Recursive");
Round(12,"Plain");
void Read<T>(T value, string name, XmlSerializerOptions opts, XmlSerializerContext? context, Func<T,bool> valid) {
    byte[] xml=S.SerializeToUtf8Bytes(value,opts);
    using var ms=new MemoryStream(xml,false);
    var a=new Segment(xml.AsMemory(0,4));
    var z=a.Add(xml.AsMemory(4));
    var seq=new ReadOnlySequence<byte>(a,0,z,z.Memory.Length);
    Run(name+"Stream",()=>{
        ms.Position=0;
        var task=context is null? S.DeserializeAsync<T>(ms,opts): S.DeserializeAsync<T>(ms,context);
        Check(task.IsCompletedSuccessfully && valid(task.Result!));
    });
    Run(name+"Pipe",()=>{
        var r=PipeReader.Create(seq);
        var task=context is null? S.DeserializeAsync<T>(r,opts):S.DeserializeAsync<T>(r,context);
        Check(task.IsCompletedSuccessfully && valid(task.Result!));
        r.Complete();
    });
}
Read(model,"DTO",o,null,m=>m.Child?.Id==15);
Read(model,"Generated",Ctx.Default.Options,Ctx.Default,m=>m.Child?.Id==15);
Read(new Drawing(Shape.NewCircle(4),3),"NestedDU",o,null,m=>m.Primary.Equals(Shape.NewCircle(4)));
Read(12,"Default",o,null,m=>m==12);
Read(12,"Xsi",new(){UseXsiTypeDiscriminator=true},null,m=>m==12);
foreach(Type type in new[]{typeof(int),typeof(Model),typeof(Many),typeof(Dictionary<string,int>),typeof(Dictionary<int,int>)}) {
    var settings=new SystemTextXmlOptions();
    var input=new SystemTextXmlInputFormatter(settings);
    var output=new SystemTextXmlOutputFormatter(settings);
    var http=new DefaultHttpContext();http.Request.ContentType="application/xml";
    var metadata = new EmptyModelMetadataProvider().GetMetadataForType(type);
    var i=new InputFormatterContext(http,"n",new ModelStateDictionary(),metadata,(s,e)=>new StreamReader(s,e));
    var w=new OutputFormatterWriteContext(http,(s,e)=>new StreamWriter(s,e),type,null) { ContentType="application/xml" };
    bool yes=type!=typeof(Dictionary<int,int>);
    Run("MVC"+(yes?type.Name:"Bad"),()=>Check(input.CanRead(i)==yes && output.CanWriteResult(w)==yes),20000);
}
var data=new byte[65536];new Random(51).NextBytes(data);
var part=new StxXmlSerializer.PartInfo("Blob",typeof(byte[]),0,"urn:test","urn:test");
var serializer=new StxXmlSerializer(null,"urn:test",false,[part],[part],false);
object[] values=[data];
foreach(bool binary in new[]{false,true}) foreach(bool header in new[]{false,true}) {
    using var ms=new MemoryStream(100000);
    void Write(){
        ms.SetLength(0);
        using var writer=binary?XmlDictionaryWriter.CreateBinaryWriter(ms,null,null,false):XmlDictionaryWriter.CreateTextWriter(ms,Encoding.UTF8,false);
        if(header) serializer.CreateMessageHeaders(values)[0].WriteHeader(writer,MessageVersion.Soap12);
        else serializer.SerializeBody(writer,null,values);
    }
    Write();
    using var reader=binary?XmlDictionaryReader.CreateBinaryReader(ms.ToArray(),XmlDictionaryReaderQuotas.Max):XmlDictionaryReader.CreateTextReader(ms.ToArray(),XmlDictionaryReaderQuotas.Max);
    Check(reader.IsStartElement("Blob","urn:test")&&Convert.FromBase64String(reader.ReadElementContentAsString()).SequenceEqual(data));
    var size=ms.Length;
    Run((binary?"Binary":"Text")+(header?"Header":"Body")+"_"+size,()=>{Write();Check(ms.Length==size);},100);
}
public sealed class Model { public Leaf? Child {get;set;} }
public sealed class Leaf { public int Id {get;set;} }
public interface I<T>{}
public sealed class Many:I<int>,I<long>,I<short>,I<decimal>,I<byte>,I<float>,I<Guid>,I<char> {public int Id{get;set;}}
public sealed class Segment:ReadOnlySequenceSegment<byte> {
 public Segment(ReadOnlyMemory<byte> m)=>Memory=m;
 public Segment Add(ReadOnlyMemory<byte> m){var s=new Segment(m){RunningIndex=Memory.Length}; Next=s; return s;}
}
[XmlSerializable(typeof(Model))]
public partial class Ctx: XmlSerializerContext;
