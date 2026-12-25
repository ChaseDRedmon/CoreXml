using System.Buffers;
using System.IO.Pipelines;
using System.Reflection;
using System.Text;
using CoreXml.Json;
using CoreXml.Serialization.Metadata;
using System.Xml.Linq;
using Xunit;

namespace CoreXml.Json.Tests;

[Collection(SequentialAllocationCollection.Name)]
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

    [Theory]
    [InlineData("+1")]
    [InlineData("01")]
    [InlineData("-01")]
    [InlineData("1.")]
    [InlineData(".5")]
    [InlineData("1e")]
    [InlineData("1e+")]
    public void Fhir_numeric_validation_rejects_non_json_numbers(string badNumber)
    {
        var fhir = XmlJsonTranscoder.ForFhirR4Directory();
        string xml = $"<Organization xmlns=\"http://hl7.org/fhir\"><extension url=\"https://example.org/n\"><valueInteger value=\"{badNumber}\"/></extension><name value=\"Org\"/></Organization>";
        Assert.Throws<InvalidDataException>(() => Wire.ToJson(fhir, xml));
    }

    [Fact]
    public void Fhir_bundle_with_narratives_and_extensions_reuses_writers_with_bounded_allocations()
    {
        var fhir = XmlJsonTranscoder.ForFhirR4Directory();
        var sb = new StringBuilder();
        sb.Append("<Bundle xmlns=\"http://hl7.org/fhir\"><type value=\"searchset\"/>");
        for (int i = 0; i < 20; i++)
        {
            sb.Append(System.Globalization.CultureInfo.InvariantCulture, $"<entry><fullUrl value=\"urn:uuid:{i}\"/><resource><Organization><id value=\"o{i}\"/><text><status value=\"generated\"/><div xmlns=\"http://www.w3.org/1999/xhtml\"><p id=\"p{i}\">Org {i}</p></div></text><active value=\"true\"/><name value=\"Name {i}\" id=\"n{i}\"/></Organization></resource></entry>");
        }
        sb.Append("</Bundle>");
        byte[] xmlBytes = Encoding.UTF8.GetBytes(sb.ToString());

        var buffer = new ArrayBufferWriter<byte>();
        fhir.XmlToJson(xmlBytes, buffer);
        byte[] jsonBytes = buffer.WrittenSpan.ToArray();

        buffer.Clear();
        fhir.JsonToXml(jsonBytes, buffer);
        byte[] roundtripXml = buffer.WrittenSpan.ToArray();
        Assert.Equal(XDocument.Parse(sb.ToString()).ToString(SaveOptions.DisableFormatting),
            XDocument.Parse(Encoding.UTF8.GetString(roundtripXml)).ToString(SaveOptions.DisableFormatting));

        long allocXmlToJson = MeasureWarm(() =>
        {
            buffer.Clear();
            fhir.XmlToJson(xmlBytes, buffer);
        });
        long allocJsonToXml = MeasureWarm(() =>
        {
            buffer.Clear();
            fhir.JsonToXml(jsonBytes, buffer);
        });

        Assert.True(allocXmlToJson < 24_576, $"Expected XmlToJson warm allocation < 24 KiB, got {allocXmlToJson} B.");
        Assert.True(allocJsonToXml < 24_576, $"Expected JsonToXml warm allocation < 24 KiB, got {allocJsonToXml} B.");
    }

    [Theory]
    [InlineData(int.MaxValue, int.MaxValue)]
    [InlineData(536_870_912, int.MaxValue)]
    [InlineData(4096, 16_388)]
    [InlineData(64, 260)]
    [InlineData(0, 4)]
    [InlineData(-100, 1)]
    public void MaxDepth_BoundaryValues_ComputeJsonDepthWithoutOverflow_AndEnforceRange(int maxDepth, int expectedJsonDepth)
    {
        var options = new XmlJsonTranscodeOptions { MaxDepth = maxDepth };
        PropertyInfo? jsonDepthProp = typeof(XmlJsonTranscodeOptions).GetProperty("JsonDepth", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(jsonDepthProp);
        int actualJsonDepth = Assert.IsType<int>(jsonDepthProp!.GetValue(options));
        Assert.Equal(expectedJsonDepth, actualJsonDepth);

        if (maxDepth is <= 0 or > 4096)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() => new XmlJsonTranscoder(options));
        }
        else
        {
            var transcoder = new XmlJsonTranscoder(options);
            Assert.Equal("""{"r":"ok"}""", Wire.ToJson(transcoder, "<r>ok</r>"));
        }
    }

    private static long MeasureWarm(Action action)
    {
        action();
        long before = GC.GetAllocatedBytesForCurrentThread();
        action();
        return GC.GetAllocatedBytesForCurrentThread() - before;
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
