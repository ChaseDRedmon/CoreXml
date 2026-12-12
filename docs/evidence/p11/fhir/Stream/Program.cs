using System.IO.Pipelines;
using System.Buffers;
using System.Diagnostics;
using System.Text.Xml;
using System.Text.Xml.Json;
using System.Text.Xml.Healthcare.Contracts.Fhir;
if (args[0] == "gc") { Console.WriteLine(System.Runtime.GCSettings.IsServerGC); return; }
int count = int.Parse(args[0]), loops = int.Parse(args[2]);
var t = XmlJsonTranscoder.ForFhirR4Directory(new XmlJsonTranscodeOptions { MaxBufferedBytes = int.Parse(args[3]) });
byte[] xml = XmlSerializer.SerializeToUtf8Bytes(FhirDirectoryFixtures.CreateDirectoryBundle(count), FhirDirectoryXmlContext.Default);
var buf = new ArrayBufferWriter<byte>();
t.XmlToJson(xml, buf);
byte[] json = buf.WrittenSpan.ToArray();
var output = new MemoryStream(2 * xml.Length);
using var input = new MemoryStream(json);
async Task Once()
{
    if (args[1] == "span") { buf.ResetWrittenCount(); t.JsonToXml(json, buf); return; }
    input.Position = 0; output.Position = 0; output.SetLength(0);
    var reader = PipeReader.Create(input, new StreamPipeReaderOptions(leaveOpen: true));
    var writer = PipeWriter.Create(output, new StreamPipeWriterOptions(minimumBufferSize: int.Parse(args[1]), leaveOpen: true));
    await t.JsonToXmlAsync(reader, writer);
    await writer.CompleteAsync();
    await reader.CompleteAsync();
}
await Once();
buf.ResetWrittenCount();
t.JsonToXml(json, buf);
if (!buf.WrittenSpan.SequenceEqual(output.GetBuffer().AsSpan(0, (int)output.Length))) throw new InvalidOperationException();
for (int i = 0; i < 35; ++i) await Once();
GC.Collect();
long before = GC.GetTotalAllocatedBytes(true);
var start = Stopwatch.GetTimestamp();
for (int i = 0; i < loops; ++i) await Once();
var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds / loops;
long allocated = (GC.GetTotalAllocatedBytes(true) - before) / loops;
Console.WriteLine($"{count} {args[1]} {args[3]} {json.Length} {buf.WrittenCount} {output.Length} {elapsed} ms {allocated} B");
