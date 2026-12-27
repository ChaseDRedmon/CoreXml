using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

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
    [TestCase(1,4095)]
    [TestCase(37,4096)]
    [TestCase(997,36863)]
    [TestCase(4096,69631)]
    [TestCase(65536,1048575)]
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
            order.ShouldNotBeNull();
            order.Id.ShouldBe(9);
            order.Customer.ShouldBe(expectedCustomer);
            NUnit.Framework.Assert.That(order.Items, Is.EqualTo(new[] { prefix + "🚀Z", "small", "💊" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        }
    }

    [Test]
    public async Task Sibling_text_owners_reuse_pages_without_publishing_skipped_children()
    {
        string parent = new('x', 40003);
        string child = new('y', 70000);
        var data = Encoding.UTF8.GetBytes($"<TextGroup><First>{parent}<Skip>ignored</Skip>after&amp;end</First>" +
            $"<Last>{child}🌳</Last></TextGroup>");
        using var source = new BoundedChunkRecordingStream(data, 997);
        var received = await Serializer.DeserializeAsync<TextGroup>(source);
        (received?.First?.Text).ShouldBe(parent + "after&end");
        (received?.Last?.Text).ShouldBe(child + "🌳");
    }

    [Test]
    public async Task Released_fragment_storage_cannot_leak_rejected_or_oversize_values()
    {
        string data = new('x', 100000);
        string start = $"<p7b-order xmlns='urn:p7b' id='42'><customer>{data}";
        const string end = "</customer></p7b-order>";
        foreach (string fault in new[] { "&missing;", "]]>", "\0" })
        {
            using var bad = new BoundedChunkRecordingStream(Encoding.UTF8.GetBytes(start + fault + end), 997);
            await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Serializer.DeserializeAsync<P7BOrder>(bad).AsTask());
            bad.CanRead.ShouldBeTrue();
        }
        using var large = new BoundedChunkRecordingStream(Encoding.UTF8.GetBytes(start + end), 997);
        var options = new XmlSerializerOptions { MaxCharactersInDocument = 65000 };
        await ShouldlyTestExtensions.ShouldThrowExactAsync<XmlProcessingException>(() => Serializer.DeserializeAsync<P7BOrder>(large, options).AsTask());
        using var next = new BoundedChunkRecordingStream("<p7b-order xmlns='urn:p7b'><customer>ok</customer></p7b-order>"u8.ToArray(), 2);
        ((await Serializer.DeserializeAsync<P7BOrder>(next))?.Customer).ShouldBe("ok");
    }

    [Test]
    public async Task Scalar_text_skips_recopying_single_nodes_and_preserves_mixed_text_and_whitespace()
    {
        string large = new('x', 70000);
        string payload = $"{large}]]&gt;\r\n&#xE9;<![CDATA[<]]><!--x-->ok";
        string expected = large + "]]>\né<ok";
        foreach (int chunk in new[] { 17, 4096 })
        {
            using var single = new BoundedChunkRecordingStream(Encoding.UTF8.GetBytes($"<String>{large}</String>"), chunk);
            (await Serializer.DeserializeAsync<string>(single)).ShouldBe(large);
            using var multiple = new BoundedChunkRecordingStream(Encoding.UTF8.GetBytes($"<String>{payload}</String>"), chunk);
            (await Serializer.DeserializeAsync<string>(multiple)).ShouldBe(expected);
            using var many = new BoundedChunkRecordingStream(
                Encoding.UTF8.GetBytes($"<List><Item>{payload}</Item><Item> </Item><Item /></List>"), chunk);
            var values = new List<string?>();
            await foreach (var item in Serializer.DeserializeAsyncEnumerable<string>(many)) values.Add(item);
            NUnit.Framework.Assert.That(values, Is.EqualTo(new[] { expected, " ", "" }).Using((System.Collections.Generic.IEqualityComparer<string?>)StringComparer.Ordinal));
        }
    }
}
