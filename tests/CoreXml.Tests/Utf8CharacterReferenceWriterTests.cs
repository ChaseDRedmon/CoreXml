using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using CoreXml;
using CoreXml.Internal.Writer;
using NativeXmlReader = System.Xml.XmlReader;
using NativeXmlWriter = System.Xml.XmlWriter;
using NativeXmlWriterSettings = System.Xml.XmlWriterSettings;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8CharacterReferenceWriterTests
{
    [TestCase(9,"&#x9;")]
    [TestCase(10,"&#xA;")]
    [TestCase(13,"&#xD;")]
    [TestCase(32,"&#x20;")]
    [TestCase(34,"&#x22;")]
    [TestCase(38,"&#x26;")]
    [TestCase(39,"&#x27;")]
    [TestCase(60,"&#x3C;")]
    [TestCase(62,"&#x3E;")]
    [TestCase(0xD7FF,"&#xD7FF;")]
    [TestCase(0xE000,"&#xE000;")]
    [TestCase(0xFFFD,"&#xFFFD;")]
    [TestCase(0x10000,"&#x10000;")]
    [TestCase(0x1F600,"&#x1F600;")]
    [TestCase(0x10FFFF,"&#x10FFFF;")]
    public void Exact_shortest_uppercase_wire_and_native_readback(int scalar, string reference)
    {
        var sink = new ArrayBufferWriter<byte>();
        var writer = Core(sink);
        writer.StartElement("r"); writer.CharacterReference(scalar); writer.EndElement(); writer.Complete();
        sink.WrittenSpan.ToArray().ShouldBe(Encoding.UTF8.GetBytes("<r>" + reference + "</r>"));
        ReadText(Encoding.UTF8.GetString(sink.WrittenSpan)).ShouldBe(char.ConvertFromUtf32(scalar));
    }

    [Test]
    public void Physical_CR_normalizes_but_referenced_CR_survives()
    {
        ReadText("<r>\r&#xD;&#x9;&#x1F600;</r>").ShouldBe("\n\r\t😀");
        var sink = new ArrayBufferWriter<byte>(); var writer = Core(sink);
        writer.XmlDeclaration(false, null); writer.StartElement("r"); writer.CharacterReference(13); writer.EndElement(); writer.Complete();
        Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<?xml version=\"1.0\"?><r>&#xD;</r>");
    }
    [TestCase(-1)]
    [TestCase(0)]
    [TestCase(1)] // XML 1.1 restricted characters remain forbidden even as references.
    [TestCase(0xB)]
    [TestCase(0x1F)]
    [TestCase(0xD800)]
    [TestCase(0xDFFF)]
    [TestCase(0xFFFE)]
    [TestCase(0xFFFF)]
    [TestCase(0x110000)]
    public void Invalid_scalar_does_not_commit_namespace_tag_and_fault_is_terminal(int scalar)
    {
        var sink = new ArrayBufferWriter<byte>(); var writer = Core(sink, ns: true);
        writer.StartElement("p:r"); writer.Attribute("xmlns:p", "urn:r");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => writer.CharacterReference(scalar));
        sink.WrittenSpan.ToArray().ShouldBeEmpty(); writer.BytesWritten.ShouldBe(0L);
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.CharacterReference(65));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.EndElement());
        sink.WrittenSpan.ToArray().ShouldBeEmpty();
    }
    [TestCase(11,false)]
    [TestCase(12,true)]
    public void Exact_document_byte_boundary(int quota, bool fits)
    {
        var sink = new ArrayBufferWriter<byte>(); var writer = Core(sink, quota);
        writer.StartElement("r"); writer.CharacterReference(13);
        if (fits) { writer.EndElement(); writer.Complete(); Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe("<r>&#xD;</r>"); writer.BytesWritten.ShouldBe(12L); }
        else { ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => writer.EndElement()); ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.CharacterReference(65)); }
    }
    [TestCase(5,false)]
    [TestCase(6,true)]
    public async Task Async_stage_includes_closing_tag_delimiter(int budget, bool fits)
    {
        using var stream = new MemoryStream();
        var writer = new Utf8XmlStreamWriter(stream, 8, 64, 8, 4096, budget, lexicalMode: true);
        await writer.StartElementAsync("r");
        if (fits) { await writer.CharacterReferenceAsync(13); Encoding.UTF8.GetString(stream.ToArray()).ShouldBe("<r>&#xD;"); await writer.EndElementAsync(); await writer.CompleteAsync(); }
        else { await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.CharacterReferenceAsync(13).AsTask()); Encoding.UTF8.GetString(stream.ToArray()).ShouldBe("<r"); await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.EndElementAsync().AsTask()); }
        stream.CanWrite.ShouldBeTrue();
    }

    [Test]
    public async Task Namespace_tag_and_reference_share_stage_and_cancellation_borrows_stream()
    {
        foreach (int budget in new[] { 25, 26 }) // <p:r xmlns:p="u"> (17) + &#x1F600; (9) = 26.
        {
            using var stream = new MemoryStream();
            var writer = new Utf8XmlStreamWriter(stream, 8, 64, 8, 4096, budget, namespaceMode: true, lexicalMode: true);
            await writer.StartElementAsync("p:r"); await writer.AttributeAsync("xmlns:p", "u");
            stream.ToArray().ShouldBeEmpty();
            if (budget == 25)
            {
                await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => writer.CharacterReferenceAsync(0x1F600).AsTask());
                stream.ToArray().ShouldBeEmpty();
            }
            else
            {
                await writer.CharacterReferenceAsync(0x1F600);
                Encoding.UTF8.GetString(stream.ToArray()).ShouldBe("<p:r xmlns:p=\"u\">&#x1F600;");
                await writer.EndElementAsync(); await writer.CompleteAsync();
                ReadText(Encoding.UTF8.GetString(stream.ToArray())).ShouldBe("😀");
            }
            stream.CanWrite.ShouldBeTrue();
        }
        using var destination = new MemoryStream();
        var canceled = new Utf8XmlStreamWriter(destination, 8, 64, 8, 4096, 64, lexicalMode: true);
        await canceled.StartElementAsync("r");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => canceled.CharacterReferenceAsync(13, cancellation.Token).AsTask());
        Encoding.UTF8.GetString(destination.ToArray()).ShouldBe("<r"); destination.CanWrite.ShouldBeTrue();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidOperationException>(() => canceled.CharacterReferenceAsync(65).AsTask());
    }
    [TestCase(13,"&#xD;")]
    [TestCase(9,"&#x9;")]
    [TestCase(60,"&#x3C;")]
    [TestCase(0xE9,"&#xE9;")]
    [TestCase(0x1F600,"&#x1F600;")]
    public void Actual_native_XmlWriter_and_adapter_have_same_lexical_output(int scalar, string reference)
    {
        var nativeText = new StringBuilder();
        using (var native = NativeXmlWriter.Create(nativeText, new NativeXmlWriterSettings { OmitXmlDeclaration = true }))
        { native.WriteStartElement("r"); Entity(native, scalar); native.WriteEndElement(); }
        var sink = new ArrayBufferWriter<byte>();
        CoreXmlWriter adapter = new CoreUtf8XmlWriter(sink, characterReferenceContent: true);
        adapter.WriteStartElement("r"); Entity(adapter, scalar); adapter.WriteEndElement(); adapter.Flush();
        string expected = "<r>" + reference + "</r>";
        nativeText.ToString().ShouldBe(expected); Encoding.UTF8.GetString(sink.WrittenSpan).ShouldBe(expected);
        ReadText(expected).ShouldBe(char.ConvertFromUtf32(scalar));
    }
    [TestCase('\uD83D','\uDE00')]
    [TestCase('x','\uD83D')]
    [TestCase('\uDE00','x')]
    public void Malformed_low_high_arguments_reject_before_tag_commit(char low, char high)
    {
        var sink = new ArrayBufferWriter<byte>();
        var writer = new CoreUtf8XmlWriter(sink, namespaceAware: true, characterReferenceContent: true);
        writer.WriteStartElement("r");
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => writer.WriteSurrogateCharEntity(low, high));
        sink.WrittenSpan.ToArray().ShouldBeEmpty();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteCharEntity('A'));
    }

    [Test]
    public void Placement_rejects_before_root_in_attribute_and_after_root()
    {
        for (int position = 0; position < 3; position++)
        {
            var sink = new ArrayBufferWriter<byte>();
            var writer = new CoreUtf8XmlWriter(sink, characterReferenceContent: true);
            if (position != 0) writer.WriteStartElement("r");
            if (position == 1) writer.WriteStartAttribute("a");
            if (position == 2) writer.WriteEndElement();
            byte[] before = sink.WrittenSpan.ToArray();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteCharEntity('A'));
            sink.WrittenSpan.ToArray().ShouldBe(before);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteCharEntity('B'));
        }
    }

    [Test]
    public void Default_off_and_active_base64_reject_without_new_bytes()
    {
        foreach (bool surrogate in new[] { false, true })
        foreach (bool base64 in new[] { false, true })
        {
            var sink = new ArrayBufferWriter<byte>();
            var writer = new CoreUtf8XmlWriter(sink, characterReferenceContent: base64, base64Content: base64);
            writer.WriteStartElement("r");
            if (base64) writer.WriteBase64(new byte[] { 1 }, 0, 1);
            byte[] before = sink.WrittenSpan.ToArray();
            var error = TestRecord.Exception(() =>
            {
                if (surrogate) writer.WriteSurrogateCharEntity('\uDE00', '\uD83D');
                else writer.WriteCharEntity('A');
            });
            if (base64) error.ShouldBeOfType<InvalidOperationException>();
            else error.ShouldBeOfType<NotSupportedException>();
            sink.WrittenSpan.ToArray().ShouldBe(before);
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteString("x"));
        }
        var buffer = new ArrayBufferWriter<byte>(); var core = new Utf8XmlWriter(buffer, 8, 64, 8, 4096);
        core.StartElement("r"); ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => core.CharacterReference(65));
        Encoding.UTF8.GetString(buffer.WrittenSpan).ShouldBe("<r");
    }

    private static Utf8XmlWriter Core(ArrayBufferWriter<byte> sink, long quota = 4096, bool ns = false) => new(sink, 8, 64, 8, quota, namespaceMode: ns, lexicalMode: true);
    private static string ReadText(string xml)
    { using var reader = NativeXmlReader.Create(new StringReader(xml)); reader.MoveToContent(); return reader.ReadElementContentAsString(); }
    // Native control and owned writer call their actual APIs, without an adapter bridge.
    private static void Entity(NativeXmlWriter writer, int scalar)
    {
        if (scalar <= 0xFFFF) writer.WriteCharEntity((char)scalar);
        else { string pair = char.ConvertFromUtf32(scalar); writer.WriteSurrogateCharEntity(pair[1], pair[0]); }
    }
    private static void Entity(CoreXmlWriter writer, int scalar)
    {
        if (scalar <= 0xFFFF) writer.WriteCharEntity((char)scalar);
        else { string pair = char.ConvertFromUtf32(scalar); writer.WriteSurrogateCharEntity(pair[1], pair[0]); }
    }
}
