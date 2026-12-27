using System.Buffers;
using System.IO;
using System.Text;
using CoreXml;
using System.Threading.Tasks;
using System.Xml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class P3Utf8ValueAdmissionTests
{
    [TestCase(false,"")]
    [TestCase(true,"")]
    [TestCase(false,"é😀\uFEFF\r\n\t<&\"'>")]
    [TestCase(true,"é😀\uFEFF\r\n\t<&\"'>")]
    public async Task Stable_utf8_slices_match_string_operations_and_leave_borrowed_stream_open(bool ns, string value)
    {
        byte[] source = Encoding.UTF8.GetBytes("!" + value + "!");
        byte[] before = (byte[])source.Clone();
        var expected = new ArrayBufferWriter<byte>();
        var strings = new Utf8XmlWriter(expected, 8, 64, 16, 4096, ns);
        strings.StartElement("r"); strings.Attribute("a", value); strings.Text(value); strings.EndElement(); strings.Complete();
        var sink = new ArrayBufferWriter<byte>();
        var sync = new Utf8XmlWriter(sink, 8, 64, 16, 4096, ns);
        sync.StartElement("r"); sync.AttributeUtf8("a", source.AsSpan(1, source.Length - 2));
        sync.TextUtf8(source.AsSpan(1, source.Length - 2)); sync.EndElement(); sync.Complete();
        sink.WrittenSpan.ToArray().ShouldBe(expected.WrittenSpan.ToArray());
        using var stream = new MemoryStream();
        var writer = new Utf8XmlStreamWriter(stream, 8, 64, 16, 4096, 256, ns);
        await writer.StartElementAsync("r");
        await writer.AttributeUtf8Async("a", source.AsMemory(1, source.Length - 2));
        if (ns)
        {
            stream.ToArray().ShouldBeEmpty(); writer.CompletedWriteBytes.ShouldBe(0L);
        }
        await writer.TextUtf8Async(source.AsMemory(1, source.Length - 2));
        await writer.EndElementAsync(); await writer.CompleteAsync(); await writer.FlushAsync();
        stream.ToArray().ShouldBe(expected.WrittenSpan.ToArray()); source.ShouldBe(before);
        using var stringStream = new MemoryStream();
        var asyncStrings = new Utf8XmlStreamWriter(stringStream, 8, 64, 16, 4096, 256, ns);
        await asyncStrings.StartElementAsync("r"); await asyncStrings.AttributeAsync("a", value);
        await asyncStrings.TextAsync(value); await asyncStrings.EndElementAsync(); await asyncStrings.CompleteAsync();
        stream.ToArray().ShouldBe(stringStream.ToArray());
        writer.BytesWritten.ShouldBe(stream.Length); writer.CompletedWriteBytes.ShouldBe(stream.Length);
        stream.CanWrite.ShouldBeTrue();
        using var native = XmlReader.Create(new MemoryStream(stream.ToArray()), new XmlReaderSettings { CloseInput = true, XmlResolver = null });
        native.MoveToContent(); native.GetAttribute("a").ShouldBe(value);
        native.ReadElementContentAsString().ShouldBe(value); native.EOF.ShouldBeTrue();
    }
    [TestCase(false)]
    [TestCase(true)]
    public async Task Ordinary_invalid_codec_values_match_sync_and_async_preflight(bool attribute)
    {
        // Retain the ordinary codec examples already used by P3TokenClosureTests.
        foreach (byte[] value in new[] { new byte[] { 0xC0 }, new byte[] { 0xE2, 0x82 }, new byte[] { 0 } })
        {
            var sink = new ArrayBufferWriter<byte>();
            var sync = new Utf8XmlWriter(sink, 8, 64, 16, 4096, namespaceMode: true);
            sync.StartElement("r");
            Should.Throw<ArgumentException>(() =>
            {
                if (attribute) sync.AttributeUtf8("a", value); else sync.TextUtf8(value);
            });
            sink.WrittenSpan.ToArray().ShouldBeEmpty(); sync.BytesWritten.ShouldBe(0L);
            using var stream = new MemoryStream();
            var writer = new Utf8XmlStreamWriter(stream, 8, 64, 16, 4096, 64, namespaceMode: true);
            await writer.StartElementAsync("r");
            await Should.ThrowAsync<ArgumentException>(async () =>
            {
                if (attribute) await writer.AttributeUtf8Async("a", value); else await writer.TextUtf8Async(value);
            });
            stream.ToArray().ShouldBeEmpty(); writer.BytesWritten.ShouldBe(0L); writer.CompletedWriteBytes.ShouldBe(0L);
            stream.CanWrite.ShouldBeTrue();
        }
    }
    [TestCase(1,4,"é😀&")]
    [TestCase(6,0,"")]
    public async Task Ordinary_text_ranges_have_sync_async_wire_and_empty_sealing_parity(int index, int count, string selected)
    {
        const string value = "!é😀&!";
        var sink = new ArrayBufferWriter<byte>(); var sync = new Utf8XmlWriter(sink, 8, 64, 16, 4096);
        sync.StartElement("r"); sync.Text(value, index, count); sync.EndElement(); sync.Complete();
        byte[] expected = Encoding.UTF8.GetBytes("<r>" + selected.Replace("&", "&amp;") + "</r>");
        sink.WrittenSpan.ToArray().ShouldBe(expected);
        using var stream = new MemoryStream(); var writer = new Utf8XmlStreamWriter(stream, 8, 64, 16, 4096, 64);
        await writer.StartElementAsync("r"); await writer.TextAsync(value, index, count);
        await writer.EndElementAsync(); await writer.CompleteAsync();
        stream.ToArray().ShouldBe(expected); writer.CompletedWriteBytes.ShouldBe(stream.Length);
    }
    [TestCase(-1,1)]
    [TestCase(0,-1)]
    [TestCase(4,0)]
    [TestCase(2,2)]
    public async Task Ordinary_text_range_argument_bounds_match_sync_and_async(int index, int count)
    {
        var sink = new ArrayBufferWriter<byte>(); var sync = new Utf8XmlWriter(sink, 8, 64, 16, 4096);
        sync.StartElement("r"); byte[] before = sink.WrittenSpan.ToArray();
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => sync.Text("abc", index, count));
        sink.WrittenSpan.ToArray().ShouldBe(before);
        using var stream = new MemoryStream(); var writer = new Utf8XmlStreamWriter(stream, 8, 64, 16, 4096, 64);
        await writer.StartElementAsync("r"); byte[] asyncBefore = stream.ToArray();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentOutOfRangeException>(() => writer.TextAsync("abc", index, count).AsTask());
        stream.ToArray().ShouldBe(asyncBefore); writer.CompletedWriteBytes.ShouldBe((long)asyncBefore.Length);
    }
}
