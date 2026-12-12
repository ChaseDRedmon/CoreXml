using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Xml;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Healthcare.Contracts.Fhir;

var label=args[0];
var charset=args[1];
bool oldBom=args[2]=="old";
var stage=args[3];
var size=int.Parse(args[4]);
Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var enc=Encoding.GetEncoding(charset,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
var header=new MediaTypeHeaderValue("application/xml"){CharSet=charset};
var headerBom=(charset=="utf-16" || (oldBom && charset is "utf-16le" or "utf-16be")) ? enc.GetPreamble():Array.Empty<byte>();
var reflection=new XmlSerializerOptions();
using var proc=Process.GetCurrentProcess();
Console.Error.WriteLine($"{Environment.Version} {Environment.ProcessorCount} {label} {charset} {stage} {size}");
foreach(var a in new[]{typeof(XmlContent).Assembly,typeof(XmlSerializer).Assembly,typeof(FhirBundle).Assembly,typeof(Inputs).Assembly})
    Console.Error.WriteLine($"{a.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(a.Location)))}");
if(stage=="directory"){
    var bundle=FhirDirectoryFixtures.CreateDirectoryBundle(size);
    Exercise(bundle,FhirDirectoryXmlContext.Default,XmlSerializer.Serialize(bundle,FhirDirectoryXmlContext.Default),true);
}else{
    var model=new Sample();
    string item= charset=="us-ascii" ? "Clinic" : "René";
    int n=size/512;
    string head="<List>",tail="</List>";
    var sb=new StringBuilder(head);
    for(int i=0;i<n;i++){
        string text=item+new string('x',128);
        model.Items.Add(text);
        sb.Append("<Item>").Append(text).Append("</Item>");
    }
    int missing=size-enc.GetByteCount(sb.ToString()+"<Item></Item>"+tail);
    var last=new string('y',missing/enc.GetByteCount("y"));
    model.Items.Add(last);
    sb.Append("<Item>").Append(last).Append("</Item>").Append(tail);
    string xml=sb.ToString();
    if(enc.GetByteCount(xml)!=size)throw new Exception("wire length");
    Exercise(model,Inputs.Default,xml,stage=="generated");
}

void Exercise<T>(T model,XmlSerializerContext ctx,string xml,bool generated) where T:class{
    var input=enc.GetBytes(xml);
    var output=headerBom.Length==0?input:[..headerBom,..input];
    using var sink=new MemoryStream(output.Length);
    bool reading=label.StartsWith("read")||label.StartsWith("enumerate");
    bool chunked=label.EndsWith("chunked");
    bool enumerate=label.StartsWith("enumerate");
    long firstTicks=0;
    int consumed=0;
    async ValueTask Invoke(bool verify){
        if(reading){
            Chunks? stream=chunked?new Chunks(input):null;
            using HttpContent content=stream is null ? new ByteArrayContent(input) : new StreamContent(stream);
            content.Headers.ContentType=header;
            if(enumerate){
                var expected=((Sample)(object)model).Items;
                int count=0;
                long origin=Stopwatch.GetTimestamp();
                await foreach(string? text in content.ReadFromXmlAsAsyncEnumerable<string>(reflection)){
                    if(count==0){
                        firstTicks+=Stopwatch.GetTimestamp()-origin;
                        consumed=stream?.BytesRead??-1;
                    }
                    if(verify&&text!=expected[count])throw new Exception("item mismatch");
                    count++;
                }
                if(count!=expected.Count)throw new Exception("missing items");
            }else{
                var value=generated?await content.ReadFromXmlAsync<T>(ctx):await content.ReadFromXmlAsync<T>(reflection);
                if(value==null)throw new Exception("null");
                if(verify&&XmlSerializer.Serialize(value,ctx)!=xml)throw new Exception("model mismatch");
            }
        }else{
            sink.SetLength(0);
            using var content=generated?XmlContent.Create(model,ctx,header):XmlContent.Create(model,header,reflection);
            if(label=="write-sync")content.CopyTo(sink,null,CancellationToken.None);
            else await content.CopyToAsync(sink);
            if(sink.Length!=output.Length||(verify&&!sink.GetBuffer().AsSpan(0,(int)sink.Length).SequenceEqual(output)))
                throw new Exception("output mismatch "+sink.Length+" vs "+output.Length);
        }
    }
    void InvokeSync(bool check){
        var task=Invoke(check);
        if(!task.IsCompleted)throw new Exception("asynchronous suspension invalidates per-thread counter");
        task.GetAwaiter().GetResult();
    }
    InvokeSync(true);
    int count=stage=="directory"?size==500?4:32:size==4096?32:3;
    for(int i=0;i<Math.Min(12,count);i++)InvokeSync(false);
    for(int sample=0;sample<5;sample++){
        firstTicks=0;
        var g0=GC.CollectionCount(0); var g1=GC.CollectionCount(1);var g2=GC.CollectionCount(2);
        long before=GC.GetAllocatedBytesForCurrentThread(),t=Stopwatch.GetTimestamp();
        for(int i=0;i<count;i++)InvokeSync(false);
        double us=(Stopwatch.GetTimestamp()-t)*1e6/Stopwatch.Frequency/count;
        double bytes=(GC.GetAllocatedBytesForCurrentThread()-before)/(double)count;
        var first=firstTicks*1e6/Stopwatch.Frequency/count;
        var delta0=GC.CollectionCount(0)-g0;var delta1=GC.CollectionCount(1)-g1;var delta2=GC.CollectionCount(2)-g2;
        proc.Refresh();
        Console.WriteLine($"{Environment.Version},{label},{stage},{size},{charset},{(reading?input.Length:output.Length)},{sample},{count},{bytes:F2},{us:F3},{first:F3},{consumed},{delta0},{delta1},{delta2},{proc.PeakWorkingSet64/1024}");
    }
    InvokeSync(true);
}
[XmlRoot("List")]
public sealed class Sample{
    [XmlElement("Item",IsUnwrapped=true)]public List<string> Items{get;set;}=[];
}
[XmlSerializable(typeof(Sample))]public sealed partial class Inputs:XmlSerializerContext;
sealed class Chunks(byte[] input):Stream{
    public int BytesRead{get;private set;}
    public override bool CanRead=>true;
    public override bool CanSeek=>false;
    public override bool CanWrite=>false;
    public override long Length=>throw new NotSupportedException();
    public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
    public override long Seek(long p,SeekOrigin o)=>throw new NotSupportedException();
    public override void Flush(){}
    public override void SetLength(long n)=>throw new NotSupportedException();
    public override void Write(byte[] a,int b,int c)=>throw new NotSupportedException();
    public override int Read(byte[] a,int b,int c)=>throw new NotSupportedException();
    public override Task<int> ReadAsync(byte[] a,int b,int c,CancellationToken ct)=>ReadAsync(a.AsMemory(b,c),ct).AsTask();
    public override ValueTask<int> ReadAsync(Memory<byte> dst,CancellationToken ct=default){
        ct.ThrowIfCancellationRequested();
        int n=Math.Min(997,Math.Min(input.Length-BytesRead,dst.Length));
        input.AsMemory(BytesRead,n).CopyTo(dst);
        BytesRead+=n;
        return ValueTask.FromResult(n);
    }
}
