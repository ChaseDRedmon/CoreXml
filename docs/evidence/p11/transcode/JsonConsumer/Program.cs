using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Xml.Json;
using System.Text.Xml.Serialization;

var map = XmlJsonTranscoder.FromContext<Batch>(Contracts.Default);
var expected = new ArrayBufferWriter<byte>();
byte[] source = Encoding.UTF8.GetBytes("<d:Batch xmlns:d='urn:batch' Id='5'>" +
    string.Concat(Enumerable.Repeat("<Entry><Amount>1.25</Amount><Active>true</Active><Description>α &amp; β</Description></Entry>", 25_000)) +
    "</d:Batch>");
map.XmlToJson(source, expected);
var input = PipeReader.Create(new ReadOnlySequence<byte>(source));
await using var output = new MemoryStream();
var writer = PipeWriter.Create(output, new StreamPipeWriterOptions(leaveOpen:true));
await map.XmlToJsonAsync(input, writer);
await input.CompleteAsync();
await writer.CompleteAsync();
if (!output.GetBuffer().AsSpan(0,(int)output.Length).SequenceEqual(expected.WrittenSpan))
    throw new InvalidDataException("Pipe output differs");
string json = Encoding.UTF8.GetString(expected.WrittenSpan);
if (!json.StartsWith("{\"Batch\":{\"@Id\":5,\"Entry\":[{\"Amount\":1.25,\"Active\":true,", StringComparison.Ordinal))
    throw new InvalidDataException("Incorrect shape");
output.Position = 0;
await using var xml = new MemoryStream();
await map.JsonToXmlAsync(output, xml);
xml.Position = 0;
await using var copy = new MemoryStream();
await map.XmlToJsonAsync(xml,copy);
if (!copy.GetBuffer().AsSpan(0,(int)copy.Length).SequenceEqual(expected.WrittenSpan))
    throw new InvalidDataException("Roundtrip differs");
var convention = new XmlJsonTranscoder();
expected.ResetWrittenCount();
convention.XmlToJson("<p>Take <b>two</b> now.</p>"u8, expected);
var narrative = new ArrayBufferWriter<byte>();
convention.JsonToXml(expected.WrittenSpan, narrative);
if (!narrative.WrittenSpan.SequenceEqual("<p>Take <b>two</b> now.</p>"u8))
    throw new InvalidDataException("Mixed content differs");
Console.WriteLine($"PASS {Environment.Version} dynamic={RuntimeFeature.IsDynamicCodeSupported} entries=25000 bytes={source.Length}/{copy.Length}");

[XmlRoot("Batch", Namespace = "urn:batch")]
public sealed class Batch
{
    public Batch() => throw new InvalidOperationException("Constructed Batch");
    [XmlAttribute("Id")]
    public int Id { get; set; }
    [XmlElement("Entry",IsUnwrapped = true)]
    public List<Entry> Entries { get; set; } = [];
}

public sealed class Entry
{
    public Entry() => throw new InvalidOperationException("Constructed Entry");
    public decimal Amount { get; set; }
    public bool Active { get; set; }
    public string? Description { get; set; }
}

[XmlSerializable(typeof(Batch))]
[XmlSerializable(typeof(Entry))]
public sealed partial class Contracts : XmlSerializerContext;
