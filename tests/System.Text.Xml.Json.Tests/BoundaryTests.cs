using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml.Json;
using System.Text.Xml.Serialization.Metadata;
using System.Xml.Linq;
using Xunit;

namespace SystemTextXml.Json.Tests;

public sealed class BoundaryTests
{
    [Theory]
    [InlineData("<r>&amp;&amp;</r>")]
    [InlineData("<r><!--123456--></r>")]
    [InlineData("<r><?x 123456?></r>")]
    public async Task Raw_token_limits_are_independent_of_read_boundaries(string xml)
    {
        var map = new XmlJsonTranscoder(new() { MaxTokenBytes = 5 });
        Assert.Throws<InvalidDataException>(() => Wire.ToJson(map, xml));
        await using var source = new ByteStream(Encoding.UTF8.GetBytes(xml));
        await using var sink = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => map.XmlToJsonAsync(source, sink));
    }

    [Fact]
    public void Quota_is_inclusive_and_intervening_markup_ends_a_lexical_text_run()
    {
        var map = new XmlJsonTranscoder(new() { MaxTokenBytes = 5 });
        Assert.Equal("""{"r":"\u0026\u0026"}""", Wire.ToJson(map, "<r>&amp;<!--12345-->&amp;</r>"));
    }

    [Fact]
    public async Task A_complete_long_string_flows_without_waiting_for_EOF()
    {
        var map = new XmlJsonTranscoder();
        var input = new Pipe();
        var output = new Pipe();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Task pump = map.JsonToXmlAsync(input.Reader, output.Writer, timeout.Token);
        string text = new('x', 40_000);
        byte[] bytes = Encoding.UTF8.GetBytes("{\"r\":\"" + text + "\"}");
        await input.Writer.WriteAsync(bytes, timeout.Token);
        ReadResult result = await output.Reader.ReadAtLeastAsync(40_007, timeout.Token);
        Assert.Equal("<r>" + text + "</r>", Encoding.UTF8.GetString(result.Buffer.ToArray()));
        output.Reader.AdvanceTo(result.Buffer.End);
        Assert.False(pump.IsCompleted);
        await input.Writer.CompleteAsync();
        await pump;
        await input.Reader.CompleteAsync();
        await output.Writer.CompleteAsync();
        await output.Reader.CompleteAsync();
    }

    [Fact]
    public void Decimal_exponents_are_normalized_for_all_XML_member_kinds()
    {
        var map = XmlJsonTranscoder.FromContext<Order>(WireContext.Default);
        string emitted = Wire.ToXml(map, """{"Order":{"Amount":1e2}}""");
        Assert.Equal("100", XElement.Parse(emitted).Element("Amount")!.Value);
        var metadata = new XmlTypeInfo<Forbidden>("R", null,
        [
            new XmlPropertyInfo("attr", typeof(decimal), _ => throw new InvalidOperationException(), null, XmlMemberKind.Attribute),
            new XmlPropertyInfo("text", typeof(decimal), _ => throw new InvalidOperationException(), null, XmlMemberKind.Text),
        ]);
        var text = XmlJsonTranscoder.FromMetadata(metadata);
        XElement root = XElement.Parse(Wire.ToXml(text, """{"R":{"@attr":1e-8,"#text":2e2}}"""));
        Assert.Equal("0.00000001", root.Attribute("attr")!.Value);
        Assert.Equal("200", root.Value);
    }

    [Fact]
    public void Reserved_XML_namespace_uses_its_builtin_prefix()
    {
        const string Uri = "http://www.w3.org/XML/1998/namespace";
        var metadata = new XmlTypeInfo<Forbidden>("R", null,
            [new XmlPropertyInfo("N", typeof(int), _ => throw new InvalidOperationException(), null)], Uri);
        var map = XmlJsonTranscoder.FromMetadata(metadata);
        string emitted = Wire.ToXml(map, Wire.ToJson(map, "<xml:R><N>1</N></xml:R>"));
        Assert.Equal("<xml:R><N>1</N></xml:R>", emitted);
    }

    [Fact]
    public void Empty_required_unwrapped_array_cannot_produce_a_missing_member()
    {
        var metadata = new XmlTypeInfo<Forbidden>("R", null,
            [new XmlPropertyInfo("Tag", typeof(List<int>), _ => throw new InvalidOperationException(), null,
                isRequired: true).WithUnwrappedCollection()]);
        var map = XmlJsonTranscoder.FromMetadata(metadata);
        Assert.Throws<InvalidDataException>(() => Wire.ToXml(map, """{"R":{"Tag":[]}}"""));
        Assert.Equal("<R><Tag>1</Tag></R>", Wire.ToXml(map, """{"R":{"Tag":[1]}}"""));
    }

    [Fact]
    public void Failed_sink_advance_is_not_retried_by_disposal()
    {
        var map = new XmlJsonTranscoder();
        var sink = new FaultingWriter();
        var error = Assert.Throws<IOException>(() => map.XmlToJson("<r><a>value</a></r>"u8, sink));
        Assert.Same(sink.Error, error);
        Assert.Equal(1, sink.Attempts);
    }

    [Fact]
    public async Task Long_separators_have_the_same_lookahead_bound_on_both_paths()
    {
        var map = new XmlJsonTranscoder(new() { MaxTokenBytes = 5 });
        string spaces = new(' ', 17_000);
        string xml = "<r" + spaces + "/>";
        string json = "{\"r\"" + spaces + ":0}";
        Assert.Throws<InvalidDataException>(() => Wire.ToJson(map, xml));
        Assert.Throws<InvalidDataException>(() => Wire.ToXml(map, json));
        await using var xmlInput = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        await using var jsonInput = new MemoryStream(Encoding.UTF8.GetBytes(json));
        await using var sink = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => map.XmlToJsonAsync(xmlInput, sink));
        await Assert.ThrowsAsync<InvalidDataException>(() => map.JsonToXmlAsync(jsonInput, sink));
        Assert.Equal(Wire.ToJson(map, "<r/>"), Wire.ToJson(map, "<r" + spaces[..10_000] + "/>"));
        Assert.Equal("<r>0</r>", Wire.ToXml(map, json.Replace(spaces, spaces[..10_000], StringComparison.Ordinal)));
    }

    private sealed class FaultingWriter : IBufferWriter<byte>
    {
        private readonly ArrayBufferWriter<byte> _buffer = new();
        internal IOException Error { get; } = new("First write failed.");
        internal int Attempts { get; private set; }

        public void Advance(int count)
        {
            Attempts++;
            if (Attempts > 1) throw new InvalidOperationException("Replayed a failed write.");
            throw Error;
        }

        public Memory<byte> GetMemory(int sizeHint = 0) => _buffer.GetMemory(sizeHint);
        public Span<byte> GetSpan(int sizeHint = 0) => _buffer.GetSpan(sizeHint);
    }

    private sealed class ByteStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> destination, CancellationToken cancellationToken = default) =>
            base.ReadAsync(destination[..Math.Min(1, destination.Length)], cancellationToken);
    }
}
