using System.Diagnostics;
using System.Text;
using System.Text.Xml.CoreWCF;
using System.Xml;
using CoreWCF.Channels;
using System.Security.Cryptography;
using System.Runtime;

const int N = 10000;
if (GCSettings.IsServerGC || Environment.Version.Major != 11 || Environment.ProcessorCount != 1
    || GC.GetGCMemoryInfo().TotalAvailableMemoryBytes != 134217728) throw new Exception("Unexpected runtime or heap");
foreach (var asm in new[] { typeof(StxXmlSerializer).Assembly, typeof(System.Text.Xml.XmlSerializer).Assembly }) {
    Console.WriteLine($"{asm.GetName().Name} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(asm.Location)))}");
}
var data = new byte[65536];
new Random(51).NextBytes(data);
var part = new StxXmlSerializer.PartInfo("Blob",typeof(byte[]),0,"urn:test","urn:test");
var serializer = new StxXmlSerializer(null,"urn:test",false,[part],[part],false);
object[] values = [data];
using var ms = new MemoryStream(100000);
void Write() {
    ms.SetLength(0);
    using (var writer = XmlDictionaryWriter.CreateTextWriter(ms, Encoding.UTF8, false))
        serializer.SerializeBody(writer,null,values);
    if(ms.Length != 87414) throw new Exception("Payload size");
}
void CheckWire() {
    using var reader = XmlDictionaryReader.CreateTextReader(ms.ToArray(),XmlDictionaryReaderQuotas.Max);
    if(!reader.IsStartElement("Blob","urn:test") || !Convert.FromBase64String(reader.ReadElementContentAsString()).SequenceEqual(data))
        throw new Exception("Bad body");
}
Write(); CheckWire();
for(int i=0; i<2000; i++) Write();
GC.Collect(2,GCCollectionMode.Forced,true,true);
GC.WaitForPendingFinalizers();
var a = GC.CollectionCount(0);
var b = GC.CollectionCount(1);
var c = GC.CollectionCount(2);
var t = GC.GetTotalPauseDuration();
long alloc = GC.GetAllocatedBytesForCurrentThread();
for(int i=0; i<N; i++) Write();
long bytes = GC.GetAllocatedBytesForCurrentThread()-alloc;
double pause = (GC.GetTotalPauseDuration()-t).TotalMilliseconds;
int gen0=GC.CollectionCount(0)-a, gen1=GC.CollectionCount(1)-b, gen2=GC.CollectionCount(2)-c;
CheckWire();
Console.WriteLine($"{Environment.Version} N={N} bytes={bytes} B/op={(double)bytes/N:F3} G0={gen0} G1={gen1} G2={gen2} paused_ms={pause:F3}");
