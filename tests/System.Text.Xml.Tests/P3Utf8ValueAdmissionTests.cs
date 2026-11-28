using System.Buffers;
using System.IO;
using System.Text;
using System.Text.Xml;
using System.Threading.Tasks;
using System.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class P3Utf8ValueAdmissionTests
{
    [Theory]
    [InlineData(false, "")]
    [InlineData(true, "")]
    [InlineData(false, "é😀\uFEFF\r\n\t<&\"'>")]
    [InlineData(true, "é😀\uFEFF\r\n\t<&\"'>")]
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
        Assert.Equal(expected.WrittenSpan.ToArray(), sink.WrittenSpan.ToArray());
        using var stream = new MemoryStream();
        var writer = new Utf8XmlStreamWriter(stream, 8, 64, 16, 4096, 256, ns);
        await writer.StartElementAsync("r");
        await writer.AttributeUtf8Async("a", source.AsMemory(1, source.Length - 2));
        if (ns)
        {
            Assert.Empty(stream.ToArray()); Assert.Equal(0L, writer.CompletedWriteBytes);
        }
        await writer.TextUtf8Async(source.AsMemory(1, source.Length - 2));
        await writer.EndElementAsync(); await writer.CompleteAsync(); await writer.FlushAsync();
        Assert.Equal(expected.WrittenSpan.ToArray(), stream.ToArray()); Assert.Equal(before, source);
        using var stringStream = new MemoryStream();
        var asyncStrings = new Utf8XmlStreamWriter(stringStream, 8, 64, 16, 4096, 256, ns);
        await asyncStrings.StartElementAsync("r"); await asyncStrings.AttributeAsync("a", value);
        await asyncStrings.TextAsync(value); await asyncStrings.EndElementAsync(); await asyncStrings.CompleteAsync();
        Assert.Equal(stringStream.ToArray(), stream.ToArray());
        Assert.Equal(stream.Length, writer.BytesWritten); Assert.Equal(stream.Length, writer.CompletedWriteBytes);
        Assert.True(stream.CanWrite);
        using var native = XmlReader.Create(new MemoryStream(stream.ToArray()), new XmlReaderSettings { CloseInput = true, XmlResolver = null });
        native.MoveToContent(); Assert.Equal(value, native.GetAttribute("a"));
        Assert.Equal(value, native.ReadElementContentAsString()); Assert.True(native.EOF);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Ordinary_invalid_codec_values_match_sync_and_async_preflight(bool attribute)
    {
        // Retain the ordinary codec examples already used by P3TokenClosureTests.
        foreach (byte[] value in new[] { new byte[] { 0xC0 }, new byte[] { 0xE2, 0x82 }, new byte[] { 0 } })
        {
            var sink = new ArrayBufferWriter<byte>();
            var sync = new Utf8XmlWriter(sink, 8, 64, 16, 4096, namespaceMode: true);
            sync.StartElement("r");
            Assert.ThrowsAny<ArgumentException>(() =>
            {
                if (attribute) sync.AttributeUtf8("a", value); else sync.TextUtf8(value);
            });
            Assert.Empty(sink.WrittenSpan.ToArray()); Assert.Equal(0L, sync.BytesWritten);
            using var stream = new MemoryStream();
            var writer = new Utf8XmlStreamWriter(stream, 8, 64, 16, 4096, 64, namespaceMode: true);
            await writer.StartElementAsync("r");
            await Assert.ThrowsAnyAsync<ArgumentException>(async () =>
            {
                if (attribute) await writer.AttributeUtf8Async("a", value); else await writer.TextUtf8Async(value);
            });
            Assert.Empty(stream.ToArray()); Assert.Equal(0L, writer.BytesWritten); Assert.Equal(0L, writer.CompletedWriteBytes);
            Assert.True(stream.CanWrite);
        }
    }

    [Theory]
    [InlineData(1, 4, "é😀&")]
    [InlineData(6, 0, "")]
    public async Task Ordinary_text_ranges_have_sync_async_wire_and_empty_sealing_parity(int index, int count, string selected)
    {
        const string value = "!é😀&!";
        var sink = new ArrayBufferWriter<byte>(); var sync = new Utf8XmlWriter(sink, 8, 64, 16, 4096);
        sync.StartElement("r"); sync.Text(value, index, count); sync.EndElement(); sync.Complete();
        byte[] expected = Encoding.UTF8.GetBytes("<r>" + selected.Replace("&", "&amp;") + "</r>");
        Assert.Equal(expected, sink.WrittenSpan.ToArray());
        using var stream = new MemoryStream(); var writer = new Utf8XmlStreamWriter(stream, 8, 64, 16, 4096, 64);
        await writer.StartElementAsync("r"); await writer.TextAsync(value, index, count);
        await writer.EndElementAsync(); await writer.CompleteAsync();
        Assert.Equal(expected, stream.ToArray()); Assert.Equal(stream.Length, writer.CompletedWriteBytes);
    }

    [Theory]
    [InlineData(-1, 1)]
    [InlineData(0, -1)]
    [InlineData(4, 0)]
    [InlineData(2, 2)]
    public async Task Ordinary_text_range_argument_bounds_match_sync_and_async(int index, int count)
    {
        var sink = new ArrayBufferWriter<byte>(); var sync = new Utf8XmlWriter(sink, 8, 64, 16, 4096);
        sync.StartElement("r"); byte[] before = sink.WrittenSpan.ToArray();
        Assert.Throws<ArgumentOutOfRangeException>(() => sync.Text("abc", index, count));
        Assert.Equal(before, sink.WrittenSpan.ToArray());
        using var stream = new MemoryStream(); var writer = new Utf8XmlStreamWriter(stream, 8, 64, 16, 4096, 64);
        await writer.StartElementAsync("r"); byte[] asyncBefore = stream.ToArray();
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(() => writer.TextAsync("abc", index, count).AsTask());
        Assert.Equal(asyncBefore, stream.ToArray()); Assert.Equal((long)asyncBefore.Length, writer.CompletedWriteBytes);
    }
}
