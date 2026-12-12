using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Xml;
using System.Security.Cryptography;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;

Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
var action=args[0];
var label=args[1];
var before=args[2]=="old";
var size=int.Parse(args[3]);
var generated=args[4]=="generated";
bool writing=action=="write", enumerate=action=="items";
var enc=Encoding.GetEncoding(label,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback);
bool addBom=label=="utf-16"||((!writing||before)&&label is "utf-16be" or "utf-16le");
var options=new XmlSerializerOptions();
var header=new MediaTypeHeaderValue("application/xml"){CharSet=label};
foreach(var asm in new[]{typeof(XmlContent).Assembly,typeof(XmlSerializer).Assembly,typeof(Feed).Assembly})
    Console.Error.WriteLine($"{asm.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(asm.Location)))}");
using var proc=Process.GetCurrentProcess();
await Exercise(4096,false);
await Exercise(size,true);

async Task Exercise(int length,bool record)
{
    // Body size excludes transport BOM. No input document is materialized by this source.
    string title=label=="windows-1252"?"René – €":"René";
    int count=length/256;
    int padding=(256-enc.GetByteCount("<Item>"+title+"</Item>"))/enc.GetByteCount("X");
    string regular=title+new string('x',padding);
    string final=title+new string('z',padding-"<List></List>".Length);
    byte[] head=enc.GetBytes("<List>"), body=enc.GetBytes("<Item>"+regular+"</Item>"), tail=enc.GetBytes("<Item>"+final+"</Item></List>");
    byte[] preamble=addBom?enc.GetPreamble():[];
    if(head.Length+(count-1)*body.Length+tail.Length!=length||body.Length!=256)throw new Exception("Length");
    using var expected=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    expected.AppendData(head);
    for(int i=0;i<count-1;i++)expected.AppendData(body);
    expected.AppendData(tail);
    byte[] digest=expected.GetHashAndReset();
    var sample=writing?new Row{Items=Enumerable.Repeat(regular,count-1).Append(final).ToList()}:null;
    using var actual=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    using var transport=new ProbeStream(head,body,tail,count,preamble,actual);
    using var http=writing ? generated?XmlContent.Create(sample!,Feed.Default,header):XmlContent.Create(sample!,header,options)
        : (HttpContent)new StreamContent(transport);
    http.Headers.ContentType=header;
    if(!writing && http.Headers.ContentLength.HasValue)throw new Exception("Not chunked");
    if(record){GC.Collect();GC.WaitForPendingFinalizers();GC.Collect();}
    proc.Refresh();
    long peakBefore=proc.PeakWorkingSet64;
    long startHeap=GC.GetTotalMemory(false);
    long startBytes=GC.GetTotalAllocatedBytes(true);
    long started=Stopwatch.GetTimestamp();
    double firstUs=0;
    bool early=false;
    int readAtFirst=0,eofAtFirst=0;
    if(writing)
    {
        await http.CopyToAsync(transport);
        if(transport.Position!=length+preamble.Length)throw new Exception("Truncated");
    }
    else if(enumerate)
    {
        int seen=0;
        await using var cursor=http.ReadFromXmlAsAsyncEnumerable<string>(options).GetAsyncEnumerator();
        var first=cursor.MoveNextAsync().AsTask();
        if(await Task.WhenAny(first,transport.Waiting.Task).WaitAsync(TimeSpan.FromSeconds(10))==first)
            early=true;
        if(!early)transport.Resume.TrySetResult();
        if(!await first)throw new Exception("Empty");
        firstUs=Stopwatch.GetElapsedTime(started).TotalMicroseconds;
        readAtFirst=(int)transport.Position;
        eofAtFirst=transport.EofCount;
        if(early)transport.Resume.TrySetResult();
        do {
            if(cursor.Current!=(++seen==count?final:regular))throw new Exception("Unexpected list item");
        } while(await cursor.MoveNextAsync());
        if(seen!=count)throw new Exception("Count");
    }
    else
    {
        transport.Resume.TrySetResult();
        var result=generated?await http.ReadFromXmlAsync<Row>(Feed.Default):await http.ReadFromXmlAsync<Row>(options);
        if(result?.Items.Count!=count)throw new Exception("Count");
        for(int i=0;i<count;i++)if(result.Items[i]!=(i==count-1?final:regular))throw new Exception("Value");
    }
    double elapsed=Stopwatch.GetElapsedTime(started).TotalMicroseconds;
    long bytes=GC.GetTotalAllocatedBytes(true)-startBytes;
    var high=Math.Max(transport.Heap,GC.GetTotalMemory(false));
    if(!actual.GetHashAndReset().AsSpan().SequenceEqual(digest))throw new Exception("Wire hash mismatch");
    if(!transport.Suspended)throw new Exception("Unexpected synchronous completion");
    proc.Refresh();
    long peakAfter=proc.PeakWorkingSet64;
    if(record)Console.WriteLine($"{Environment.Version},{label},{action},{args[4]},{length},{preamble.Length},{count},{transport.MaxOperation},{transport.Position},{bytes},{startHeap},{high},{peakBefore/1024},{peakAfter/1024},{firstUs:F3},{readAtFirst},{early},{eofAtFirst},{elapsed:F3},{Convert.ToHexString(digest)}");
}
[XmlRoot("List")]
public sealed class Row{[XmlElement("Item",IsUnwrapped=true)]public List<string> Items{get;set;}=[];}
[XmlSerializable(typeof(Row))]public sealed partial class Feed:XmlSerializerContext;
sealed class ProbeStream(byte[] head, byte[] item,byte[] tail,int count,byte[] bom,IncrementalHash digest):Stream
{
    public TaskCompletionSource Waiting{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    public TaskCompletionSource Resume{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
    int pos;
    public int MaxOperation;
    public int EofCount;
    public bool Suspended;
    public long Heap;
    public override long Position{get=>pos;set=>throw new NotSupportedException();}
    public override bool CanSeek=>false;
    public override bool CanRead=>true;
    public override bool CanWrite=>true;
    public override long Length=>throw new NotSupportedException();
    public override long Seek(long s,SeekOrigin o)=>throw new NotSupportedException();
    public override void SetLength(long n)=>throw new NotSupportedException();
    public override void Flush(){}
    public override Task FlushAsync(CancellationToken ct)=>Task.CompletedTask;
    public override void Write(byte[] input,int offset,int n)=>throw new Exception("Synchronous I/O");
    public override int Read(byte[] b,int o,int n)=>throw new Exception("Synchronous I/O");
    public override Task<int> ReadAsync(byte[] b,int o,int n,CancellationToken ct)=>ReadAsync(b.AsMemory(o,n),ct).AsTask();
    public override Task WriteAsync(byte[] b,int o,int n,CancellationToken ct)=>WriteAsync(b.AsMemory(o,n),ct).AsTask();

    void Record(ReadOnlySpan<byte> data)
    {
        int prefix=Math.Min(data.Length,Math.Max(0,bom.Length-pos));
        if(prefix>0&&!data[..prefix].SequenceEqual(bom.AsSpan(pos,prefix)))throw new Exception("BOM");
        digest.AppendData(data[prefix..]);
        MaxOperation=Math.Max(MaxOperation,data.Length);
        if(pos==0||pos/32768!=(pos+data.Length)/32768||data.IsEmpty)Heap=Math.Max(Heap,GC.GetTotalMemory(false));
        pos+=data.Length;
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> input,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        await Task.Yield();
        Suspended=true;
        Record(input.Span);
    }

    public override async ValueTask<int> ReadAsync(Memory<byte> dst,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(pos>=2048&&!Resume.Task.IsCompleted){
            Waiting.TrySetResult();
            await Resume.Task.WaitAsync(ct);
        }
        await Task.Yield();
        Suspended=true;
        int n=0,limit=Math.Min(dst.Length,997);
        while(n<limit){
            int i=pos+n;
            ReadOnlySpan<byte> chunk;
            if(i<bom.Length)chunk=bom.AsSpan(i);
            else if((i-=bom.Length)<head.Length)chunk=head.AsSpan(i);
            else if((i-=head.Length)<item.Length*(count-1))chunk=item.AsSpan(i%item.Length);
            else if((i-=item.Length*(count-1))<tail.Length)chunk=tail.AsSpan(i);
            else break;
            var part=chunk[..Math.Min(limit-n,chunk.Length)];
            part.CopyTo(dst.Span[n..]);n+=part.Length;
        }
        if(n==0&&!dst.IsEmpty)EofCount++;
        Record(dst.Span[..n]);
        return n;
    }
}
