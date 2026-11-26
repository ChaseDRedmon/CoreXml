using System.Buffers;
using System.Text;
using System.Text.Xml;
using static System.Text.Xml.Utf8XmlReader;

const string wire = "<?xml version=\"1.0\" encoding=\"UTF-8\"?><p:r xmlns:p=\"urn:r\" a=\"&lt;&amp;&quot;\">é😀&amp;<!--note--><?go now?><![CDATA[x<y]]></p:r>";
Token[] expected =
[
    new(TokenKind.XmlDeclaration, "xml", "version=\"1.0\" encoding=\"UTF-8\""),
    new(TokenKind.StartElement, "p:r", "") { NamespaceUri = "urn:r" },
    new(TokenKind.NamespaceDeclaration, "xmlns:p", "urn:r") { NamespaceUri = "http://www.w3.org/2000/xmlns/" },
    new(TokenKind.Attribute, "a", "<&\""),
    new(TokenKind.Text, "", "é😀&"),
    new(TokenKind.Comment, "", "note"),
    new(TokenKind.ProcessingInstruction, "go", "now"),
    new(TokenKind.CData, "", "x<y"),
    new(TokenKind.EndElement, "p:r", "") { NamespaceUri = "urn:r" }
];

// Public buffer writer, independently checked against literal bytes (not just a round trip).
var sink = new ArrayBufferWriter<byte>();
var writer = new Utf8XmlWriter(sink, 8, 64, 8, 4096, namespaceMode: true, lexicalMode: true);
writer.XmlDeclaration(true, null);
writer.StartElement("p:r");
writer.Attribute("xmlns:p", "urn:r");
writer.Attribute("a", "<&\"");
writer.Text("é😀&");
writer.Comment("note");
writer.ProcessingInstruction("go", "now");
writer.CData("x<y");
writer.EndElement();
writer.Complete();
Check(sink.WrittenSpan.SequenceEqual(Encoding.UTF8.GetBytes(wire)), "buffer writer literal wire");
Check(writer.BytesWritten == sink.WrittenCount, "buffer byte count");

// Each byte is a distinct segment: UTF-8 scalars, references and lexical markup cross segments.
byte[] bytes = Encoding.UTF8.GetBytes(wire);
var first = new Segment(bytes.AsMemory(0, 1));
var last = first;
for (int i = 1; i < bytes.Length; i++) last = last.Append(bytes.AsMemory(i, 1));
var sequence = new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
var reader = new Utf8XmlReader(namespaceAware: true, lexicalMode: true);
var tokens = reader.Feed(sequence, true, out SequencePosition consumed);
Check(sequence.Slice(consumed).IsEmpty, "sequence consumed through End");
Check(tokens.SequenceEqual(expected), "sequence tokens, namespaces and lexical values");

// Stream adapters borrow caller streams. Use real async operations through successful EOF.
using var destination = new MemoryStream();
var streamWriter = new Utf8XmlStreamWriter(destination, 8, 64, 8, 4096, 1024,
    namespaceMode: true, lexicalMode: true);
await streamWriter.XmlDeclarationAsync(true, null);
await streamWriter.StartElementAsync("p:r");
await streamWriter.AttributeAsync("xmlns:p", "urn:r");
await streamWriter.AttributeAsync("a", "<&\"");
await streamWriter.TextAsync("é😀&");
await streamWriter.CommentAsync("note");
await streamWriter.ProcessingInstructionAsync("go", "now");
await streamWriter.CDataAsync("x<y");
await streamWriter.EndElementAsync();
await streamWriter.CompleteAsync();
await streamWriter.FlushAsync();
Check(destination.CanWrite, "output remains borrowed/open");
Check(destination.ToArray().AsSpan().SequenceEqual(bytes), "stream writer literal wire");
Check(streamWriter.BytesWritten == bytes.Length, "stream byte count");

// Start at a nonzero position to exercise current-position ownership, not seeking by adapter.
using var source = new MemoryStream(new byte[] { 0xFF }.Concat(bytes).ToArray());
source.Position = 1;
var actual = new List<Token>();
using (var streamReader = new Utf8XmlStreamReader(source, bufferSize: 1,
    namespaceAware: true, lexicalMode: true))
{
    while (await streamReader.ReadAsync() is { } batch) actual.AddRange(batch);
    Check(await streamReader.ReadAsync() is null, "stable final EOF");
}
Check(source.CanRead && source.Position == source.Length, "input remains borrowed/open at EOF");
Check(actual.SequenceEqual(expected), "stream tokens through validated EOF");
Check(tokens.SequenceEqual(expected), "owned sequence tokens survive later operations");
byte[] versioned = "<?xml version='1.7'?><r/>"u8.ToArray();
var versionReader = new Utf8XmlReader(null, false, true, allowXml10VersionNumbers: true);
var versionTokens = versionReader.Feed(versioned, true, out int versionConsumed);
Check(versionConsumed == versioned.Length && versionTokens[0] == new Token(TokenKind.XmlDeclaration, "xml", "version='1.7'"), "literal 1.7 declaration");
using var versionStream = new MemoryStream(versioned);
using var versionAdapter = new Utf8XmlStreamReader(versionStream, 1, null, false, true, allowXml10VersionNumbers: true);
actual.Clear();
while (await versionAdapter.ReadAsync() is { } batch) actual.AddRange(batch);
Check(actual.SequenceEqual(versionTokens), "opt-in versioned stream through EOF");
// Both public character-reference APIs retain lexical references, including CR.
const string referenceWire = "<r>&#x3C;&#xD;&#x9;&#x1F600;</r>";
var referenceSink = new ArrayBufferWriter<byte>();
var referenceWriter = new Utf8XmlWriter(referenceSink, 8, 64, 8, 4096, lexicalMode: true);
referenceWriter.StartElement("r");
foreach (int scalar in new[] { 60, 13, 9, 0x1F600 }) referenceWriter.CharacterReference(scalar);
referenceWriter.EndElement(); referenceWriter.Complete();
Check(referenceSink.WrittenSpan.SequenceEqual(Encoding.UTF8.GetBytes(referenceWire)), "reference buffer literal wire");
using var referenceStream = new MemoryStream();
var referenceAsync = new Utf8XmlStreamWriter(referenceStream, 8, 64, 8, 4096, 64, lexicalMode: true);
await referenceAsync.StartElementAsync("r");
foreach (int scalar in new[] { 60, 13, 9, 0x1F600 }) await referenceAsync.CharacterReferenceAsync(scalar);
await referenceAsync.EndElementAsync(); await referenceAsync.CompleteAsync();
Check(referenceStream.ToArray().AsSpan().SequenceEqual(Encoding.UTF8.GetBytes(referenceWire)), "reference async literal wire");
Check(referenceStream.CanWrite, "reference output borrowed");
foreach (byte[] output in new[] { referenceSink.WrittenSpan.ToArray(), referenceStream.ToArray() })
{
    using var native = System.Xml.XmlReader.Create(new MemoryStream(output));
    native.MoveToContent();
    Check(native.ReadElementContentAsString() == "<\r\t😀", "native reference readback preserves CR");
    var referenceTokens = new Utf8XmlReader().Feed(output, true, out int used);
    Check(used == output.Length && referenceTokens.Single(t => t.Kind == TokenKind.Text).Value == "<\r\t😀", "token reference readback");
}
Console.WriteLine("PASS: four public UTF-8 token APIs; package-only sequence/namespace/lexical/borrowed-stream consumer; opt-in VersionNum and character references.");

static void Check(bool condition, string name)
{
    if (!condition) throw new InvalidOperationException("FAIL: " + name);
}

sealed class Segment : ReadOnlySequenceSegment<byte>
{
    public Segment(ReadOnlyMemory<byte> memory) => Memory = memory;
    public Segment Append(ReadOnlyMemory<byte> memory)
    {
        var next = new Segment(memory) { RunningIndex = RunningIndex + Memory.Length };
        Next = next;
        return next;
    }
}
