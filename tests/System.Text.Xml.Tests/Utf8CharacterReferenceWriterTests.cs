using System.Buffers;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Experimental.Writer;
using NativeXmlReader = System.Xml.XmlReader;
using NativeXmlWriter = System.Xml.XmlWriter;
using NativeXmlWriterSettings = System.Xml.XmlWriterSettings;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class Utf8CharacterReferenceWriterTests
{
    [Theory]
    [InlineData(9, "&#x9;")]
    [InlineData(10, "&#xA;")]
    [InlineData(13, "&#xD;")]
    [InlineData(32, "&#x20;")]
    [InlineData(34, "&#x22;")]
    [InlineData(38, "&#x26;")]
    [InlineData(39, "&#x27;")]
    [InlineData(60, "&#x3C;")]
    [InlineData(62, "&#x3E;")]
    [InlineData(0xD7FF, "&#xD7FF;")]
    [InlineData(0xE000, "&#xE000;")]
    [InlineData(0xFFFD, "&#xFFFD;")]
    [InlineData(0x10000, "&#x10000;")]
    [InlineData(0x1F600, "&#x1F600;")]
    [InlineData(0x10FFFF, "&#x10FFFF;")]
    public void Exact_shortest_uppercase_wire_and_native_readback(int scalar, string reference)
    {
        var sink = new ArrayBufferWriter<byte>();
        var writer = Core(sink);
        writer.StartElement("r"); writer.CharacterReference(scalar); writer.EndElement(); writer.Complete();
        Assert.Equal(Encoding.UTF8.GetBytes("<r>" + reference + "</r>"), sink.WrittenSpan.ToArray());
        Assert.Equal(char.ConvertFromUtf32(scalar), ReadText(Encoding.UTF8.GetString(sink.WrittenSpan)));
    }

    [Fact]
    public void Physical_CR_normalizes_but_referenced_CR_survives()
    {
        Assert.Equal("\n\r\t😀", ReadText("<r>\r&#xD;&#x9;&#x1F600;</r>"));
        var sink = new ArrayBufferWriter<byte>(); var writer = Core(sink);
        writer.XmlDeclaration(false, null); writer.StartElement("r"); writer.CharacterReference(13); writer.EndElement(); writer.Complete();
        Assert.Equal("<?xml version=\"1.0\"?><r>&#xD;</r>", Encoding.UTF8.GetString(sink.WrittenSpan));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(1)] // XML 1.1 restricted characters remain forbidden even as references.
    [InlineData(0xB)]
    [InlineData(0x1F)]
    [InlineData(0xD800)]
    [InlineData(0xDFFF)]
    [InlineData(0xFFFE)]
    [InlineData(0xFFFF)]
    [InlineData(0x110000)]
    public void Invalid_scalar_does_not_commit_namespace_tag_and_fault_is_terminal(int scalar)
    {
        var sink = new ArrayBufferWriter<byte>(); var writer = Core(sink, ns: true);
        writer.StartElement("p:r"); writer.Attribute("xmlns:p", "urn:r");
        Assert.Throws<ArgumentOutOfRangeException>(() => writer.CharacterReference(scalar));
        Assert.Empty(sink.WrittenSpan.ToArray()); Assert.Equal(0L, writer.BytesWritten);
        Assert.Throws<InvalidOperationException>(() => writer.CharacterReference(65));
        Assert.Throws<InvalidOperationException>(() => writer.EndElement());
        Assert.Empty(sink.WrittenSpan.ToArray());
    }

    [Theory]
    [InlineData(11, false)]
    [InlineData(12, true)]
    public void Exact_document_byte_boundary(int quota, bool fits)
    {
        var sink = new ArrayBufferWriter<byte>(); var writer = Core(sink, quota);
        writer.StartElement("r"); writer.CharacterReference(13);
        if (fits) { writer.EndElement(); writer.Complete(); Assert.Equal("<r>&#xD;</r>", Encoding.UTF8.GetString(sink.WrittenSpan)); Assert.Equal(12L, writer.BytesWritten); }
        else { Assert.Throws<InvalidOperationException>(() => writer.EndElement()); Assert.Throws<InvalidOperationException>(() => writer.CharacterReference(65)); }
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(6, true)]
    public async Task Async_stage_includes_closing_tag_delimiter(int budget, bool fits)
    {
        using var stream = new MemoryStream();
        var writer = new Utf8XmlStreamWriter(stream, 8, 64, 8, 4096, budget, lexicalMode: true);
        await writer.StartElementAsync("r");
        if (fits) { await writer.CharacterReferenceAsync(13); Assert.Equal("<r>&#xD;", Encoding.UTF8.GetString(stream.ToArray())); await writer.EndElementAsync(); await writer.CompleteAsync(); }
        else { await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CharacterReferenceAsync(13).AsTask()); Assert.Equal("<r", Encoding.UTF8.GetString(stream.ToArray())); await Assert.ThrowsAsync<InvalidOperationException>(() => writer.EndElementAsync().AsTask()); }
        Assert.True(stream.CanWrite);
    }

    [Fact]
    public async Task Namespace_tag_and_reference_share_stage_and_cancellation_borrows_stream()
    {
        foreach (int budget in new[] { 25, 26 }) // <p:r xmlns:p="u"> (17) + &#x1F600; (9) = 26.
        {
            using var stream = new MemoryStream();
            var writer = new Utf8XmlStreamWriter(stream, 8, 64, 8, 4096, budget, namespaceMode: true, lexicalMode: true);
            await writer.StartElementAsync("p:r"); await writer.AttributeAsync("xmlns:p", "u");
            Assert.Empty(stream.ToArray());
            if (budget == 25)
            {
                await Assert.ThrowsAsync<InvalidOperationException>(() => writer.CharacterReferenceAsync(0x1F600).AsTask());
                Assert.Empty(stream.ToArray());
            }
            else
            {
                await writer.CharacterReferenceAsync(0x1F600);
                Assert.Equal("<p:r xmlns:p=\"u\">&#x1F600;", Encoding.UTF8.GetString(stream.ToArray()));
                await writer.EndElementAsync(); await writer.CompleteAsync();
                Assert.Equal("😀", ReadText(Encoding.UTF8.GetString(stream.ToArray())));
            }
            Assert.True(stream.CanWrite);
        }
        using var destination = new MemoryStream();
        var canceled = new Utf8XmlStreamWriter(destination, 8, 64, 8, 4096, 64, lexicalMode: true);
        await canceled.StartElementAsync("r");
        using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => canceled.CharacterReferenceAsync(13, cancellation.Token).AsTask());
        Assert.Equal("<r", Encoding.UTF8.GetString(destination.ToArray())); Assert.True(destination.CanWrite);
        await Assert.ThrowsAsync<InvalidOperationException>(() => canceled.CharacterReferenceAsync(65).AsTask());
    }

    [Theory]
    [InlineData(13, "&#xD;")]
    [InlineData(9, "&#x9;")]
    [InlineData(60, "&#x3C;")]
    [InlineData(0xE9, "&#xE9;")]
    [InlineData(0x1F600, "&#x1F600;")]
    public void Actual_native_XmlWriter_and_adapter_have_same_lexical_output(int scalar, string reference)
    {
        var nativeText = new StringBuilder();
        using (var native = NativeXmlWriter.Create(nativeText, new NativeXmlWriterSettings { OmitXmlDeclaration = true }))
        { native.WriteStartElement("r"); Entity(native, scalar); native.WriteEndElement(); }
        var sink = new ArrayBufferWriter<byte>();
        CoreXmlWriter adapter = new FifthEditionXmlWriter(sink, characterReferenceContent: true);
        adapter.WriteStartElement("r"); Entity(adapter, scalar); adapter.WriteEndElement(); adapter.Flush();
        string expected = "<r>" + reference + "</r>";
        Assert.Equal(expected, nativeText.ToString()); Assert.Equal(expected, Encoding.UTF8.GetString(sink.WrittenSpan));
        Assert.Equal(char.ConvertFromUtf32(scalar), ReadText(expected));
    }

    [Theory]
    [InlineData('\uD83D', '\uDE00')]
    [InlineData('x', '\uD83D')]
    [InlineData('\uDE00', 'x')]
    public void Malformed_low_high_arguments_reject_before_tag_commit(char low, char high)
    {
        var sink = new ArrayBufferWriter<byte>();
        var writer = new FifthEditionXmlWriter(sink, namespaceAware: true, characterReferenceContent: true);
        writer.WriteStartElement("r");
        Assert.Throws<ArgumentException>(() => writer.WriteSurrogateCharEntity(low, high));
        Assert.Empty(sink.WrittenSpan.ToArray());
        Assert.Throws<InvalidOperationException>(() => writer.WriteCharEntity('A'));
    }

    [Fact]
    public void Placement_rejects_before_root_in_attribute_and_after_root()
    {
        for (int position = 0; position < 3; position++)
        {
            var sink = new ArrayBufferWriter<byte>();
            var writer = new FifthEditionXmlWriter(sink, characterReferenceContent: true);
            if (position != 0) writer.WriteStartElement("r");
            if (position == 1) writer.WriteStartAttribute("a");
            if (position == 2) writer.WriteEndElement();
            byte[] before = sink.WrittenSpan.ToArray();
            Assert.Throws<InvalidOperationException>(() => writer.WriteCharEntity('A'));
            Assert.Equal(before, sink.WrittenSpan.ToArray());
            Assert.Throws<InvalidOperationException>(() => writer.WriteCharEntity('B'));
        }
    }

    [Fact]
    public void Default_off_and_active_base64_reject_without_new_bytes()
    {
        foreach (bool surrogate in new[] { false, true })
        foreach (bool base64 in new[] { false, true })
        {
            var sink = new ArrayBufferWriter<byte>();
            var writer = new FifthEditionXmlWriter(sink, characterReferenceContent: base64, base64Content: base64);
            writer.WriteStartElement("r");
            if (base64) writer.WriteBase64(new byte[] { 1 }, 0, 1);
            byte[] before = sink.WrittenSpan.ToArray();
            var error = Xunit.Record.Exception(() =>
            {
                if (surrogate) writer.WriteSurrogateCharEntity('\uDE00', '\uD83D');
                else writer.WriteCharEntity('A');
            });
            if (base64) Assert.IsType<InvalidOperationException>(error);
            else Assert.IsType<NotSupportedException>(error);
            Assert.Equal(before, sink.WrittenSpan.ToArray());
            Assert.Throws<InvalidOperationException>(() => writer.WriteString("x"));
        }
        var buffer = new ArrayBufferWriter<byte>(); var core = new Utf8XmlWriter(buffer, 8, 64, 8, 4096);
        core.StartElement("r"); Assert.Throws<InvalidOperationException>(() => core.CharacterReference(65));
        Assert.Equal("<r", Encoding.UTF8.GetString(buffer.WrittenSpan));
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
