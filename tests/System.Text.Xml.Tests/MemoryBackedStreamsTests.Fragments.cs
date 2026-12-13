using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class SplitText
{
    [XmlText] public string? Text { get; set; }
}

public sealed class TextGroup
{
    public SplitText? First { get; set; }
    public SplitText? Last { get; set; }
}

public sealed partial class MemoryBackedStreamsTests
{
    [Theory]
    [InlineData(1, 4095)]
    [InlineData(37, 4096)]
    [InlineData(997, 36863)]
    [InlineData(4096, 69631)]
    [InlineData(65536, 1048575)]
    public async Task Fragmented_text_preserves_surrogate_pairs_entities_and_multiple_siblings(int chunk, int length)
    {
        string prefix = new('a', length);
        string wire = $"<p7b-order xmlns='urn:p7b' id='9'><customer>{prefix}🏥&amp;é\r\n<![CDATA[B<C]]>ok</customer>" +
            $"<item>{prefix}&#x1F680;Z</item><item>small</item><item>💊</item></p7b-order>";
        byte[] data = Encoding.UTF8.GetBytes(wire);
        string expectedCustomer = prefix + "🏥&é\nB<Cok";
        foreach (bool generated in new[] { false, true })
        {
            using var source = new BoundedChunkRecordingStream(data, chunk);
            var value = generated ? await Serializer.DeserializeAsync<P7BOrder>(source, P7BOrderContext.Default)
                                  : await Serializer.DeserializeAsync<P7BOrder>(source);
            Check(value);
        }

        var sequence = BuildSegmentedSequence(data, [chunk, 127], includeEmptySegments: true);
        var pipe = PipeReader.Create(sequence);
        try { Check(await Serializer.DeserializeAsync<P7BOrder>(pipe)); }
        finally { await pipe.CompleteAsync(); }

        void Check(P7BOrder? order)
        {
            Assert.NotNull(order);
            Assert.Equal(9, order.Id);
            Assert.Equal(expectedCustomer, order.Customer);
            Assert.Equal(new[] { prefix + "🚀Z", "small", "💊" }, order.Items, StringComparer.Ordinal);
        }
    }

    [Fact]
    public async Task Sibling_text_owners_reuse_pages_without_publishing_skipped_children()
    {
        string parent = new('x', 40003);
        string child = new('y', 70000);
        var data = Encoding.UTF8.GetBytes($"<TextGroup><First>{parent}<Skip>ignored</Skip>after&amp;end</First>" +
            $"<Last>{child}🌳</Last></TextGroup>");
        using var source = new BoundedChunkRecordingStream(data, 997);
        var received = await Serializer.DeserializeAsync<TextGroup>(source);
        Assert.Equal(parent + "after&end", received?.First?.Text);
        Assert.Equal(child + "🌳", received?.Last?.Text);
    }

    [Fact]
    public async Task Released_fragment_storage_cannot_leak_rejected_or_oversize_values()
    {
        string data = new('x', 100000);
        string start = $"<p7b-order xmlns='urn:p7b' id='42'><customer>{data}";
        const string end = "</customer></p7b-order>";
        foreach (string fault in new[] { "&missing;", "]]>", "\0" })
        {
            using var bad = new BoundedChunkRecordingStream(Encoding.UTF8.GetBytes(start + fault + end), 997);
            await Assert.ThrowsAsync<XmlProcessingException>(() => Serializer.DeserializeAsync<P7BOrder>(bad).AsTask());
            Assert.True(bad.CanRead);
        }
        using var large = new BoundedChunkRecordingStream(Encoding.UTF8.GetBytes(start + end), 997);
        var options = new XmlSerializerOptions { MaxCharactersInDocument = 65000 };
        await Assert.ThrowsAsync<XmlProcessingException>(() => Serializer.DeserializeAsync<P7BOrder>(large, options).AsTask());
        using var next = new BoundedChunkRecordingStream("<p7b-order xmlns='urn:p7b'><customer>ok</customer></p7b-order>"u8.ToArray(), 2);
        Assert.Equal("ok", (await Serializer.DeserializeAsync<P7BOrder>(next))?.Customer);
    }

    [Fact]
    public async Task Scalar_text_skips_recopying_single_nodes_and_preserves_mixed_text_and_whitespace()
    {
        string large = new('x', 70000);
        string payload = $"{large}]]&gt;\r\n&#xE9;<![CDATA[<]]><!--x-->ok";
        string expected = large + "]]>\né<ok";
        foreach (int chunk in new[] { 17, 4096 })
        {
            using var single = new BoundedChunkRecordingStream(Encoding.UTF8.GetBytes($"<String>{large}</String>"), chunk);
            Assert.Equal(large, await Serializer.DeserializeAsync<string>(single));
            using var multiple = new BoundedChunkRecordingStream(Encoding.UTF8.GetBytes($"<String>{payload}</String>"), chunk);
            Assert.Equal(expected, await Serializer.DeserializeAsync<string>(multiple));
            using var many = new BoundedChunkRecordingStream(
                Encoding.UTF8.GetBytes($"<List><Item>{payload}</Item><Item> </Item><Item /></List>"), chunk);
            var values = new List<string?>();
            await foreach (var item in Serializer.DeserializeAsyncEnumerable<string>(many)) values.Add(item);
            Assert.Equal(new[] { expected, " ", "" }, values, StringComparer.Ordinal);
        }
    }
}
