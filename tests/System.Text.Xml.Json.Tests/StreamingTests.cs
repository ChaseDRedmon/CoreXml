using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Json;
using System.Text.Xml.Serialization;
using SystemTextXml.TestSupport;
using Xunit;

namespace SystemTextXml.Json.Tests;

public sealed partial class StreamingTests
{
    [Fact]
    public void Json_assembly_uses_ConfigureAwaitOptions_for_Task_awaits()
    {
        var summary = AsyncMetadataInspector.InspectFile(typeof(XmlJsonTranscoder).Assembly.Location);
        Assert.True(summary.OptionsTaskConfigureAwaitCount > 0, "Expected Task.ConfigureAwait(ConfigureAwaitOptions) references in System.Text.Xml.Json.");
        Assert.Equal(0, summary.BoolTaskConfigureAwaitCount);
        Assert.Empty(summary.BoolTaskConfigureAwaitEntries);
        AssertJsonAsyncLowering(summary);
    }

    private static partial void AssertJsonAsyncLowering(AsyncMetadataInspector.Summary summary);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Every_byte_boundary_preserves_tokens_in_both_directions(bool schema)
    {
        var map = schema ? XmlJsonTranscoder.FromContext<Order>(WireContext.Default) : new XmlJsonTranscoder();
        string xml = schema ? SchemaTests.Input : "<r x='&#x1F603;'>a😀<![CDATA[é]]><p>a&amp;b</p> end</r>";
        string json = Wire.ToJson(map, xml);
        byte[] input = Encoding.UTF8.GetBytes(xml);
        byte[] expected = Encoding.UTF8.GetBytes(json);
        byte[] restored = Encoding.UTF8.GetBytes(Wire.ToXml(map, json));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        for (int split = 1; split < input.Length; split++)
            Assert.Equal(expected, await Transcode(map, input, split, true, timeout.Token));
        for (int split = 1; split < expected.Length; split++)
            Assert.Equal(restored, await Transcode(map, expected, split, false, timeout.Token));
    }

    [Theory]
    [InlineData("<Code>abc</Code><Name>A &amp; B&#33;</Name><Flag>1</Flag>", "abc", "A & B!")]
    [InlineData("<Code></Code><Name>A<![CDATA[ & ]]>B<!--name--></Name><Flag>true</Flag>", "", "A & B")]
    [InlineData("<Code>abc</Code><Name>é😃&#xD;</Name><Flag>true</Flag>", "abc", "é😃\r")]
    [InlineData("<Code>abc</Code><Flag>true</Flag><Name>last</Name>", "abc", "last")]
    public async Task Complete_scalars_and_fallback_tokens_agree_at_every_boundary(string body, string code, string name)
    {
        var map = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default);
        string xml = "<Record>" + body + "</Record>";
        string json = Wire.ToJson(map, xml);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var record = document.RootElement.GetProperty("Record");
        Assert.Equal(code, record.GetProperty("Code").GetString());
        Assert.Equal(name, record.GetProperty("Name").GetString());
        Assert.True(record.GetProperty("Flag").GetBoolean());
        // A namespace binding on the parent forces the ordinary token path.
        Assert.Equal(json, Wire.ToJson(map, "<Record xmlns:p='urn:unused'>" + body + "</Record>"));
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        byte[] expected = Encoding.UTF8.GetBytes(json);
        string restored = Wire.ToXml(map, json);
        var independent = System.Xml.Linq.XElement.Parse(restored);
        Assert.Equal(code, independent.Element("Code")!.Value);
        Assert.Equal(name, independent.Element("Name")!.Value);
        Assert.Equal("true", independent.Element("Flag")!.Value);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        for (int split = 1; split < bytes.Length; split++)
            Assert.Equal(expected, await Transcode(map, bytes, split, true, timeout.Token));
        byte[] emitted = Encoding.UTF8.GetBytes(restored);
        for (int split = 1; split < expected.Length; split++)
            Assert.Equal(emitted, await Transcode(map, expected, split, false, timeout.Token));
    }

    [Theory]
    [InlineData("<Code>abc</Code><Code>abc</Code>")]
    [InlineData("<Code>abc</Wrong>")]
    [InlineData("<Code>abc]]></Code>")]
    [InlineData("<Code>abc&bad;</Code>")]
    [InlineData("<Code>abc&#0;</Code>")]
    [InlineData("<Code>abc</Code><Name xmlns='urn:other'>bad</Name>")]
    [InlineData("<Code>abc</Code><Flag>untrue</Flag>")]
    [InlineData("<Code>abc</Code><Name>bad\u0001</Name>")]
    public void Scalar_matching_preserves_validation(string body)
    {
        var map = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default);
        var error = Xunit.Record.Exception(() => Wire.ToJson(map, "<Record>" + body + "</Record>"));
        Assert.True(error is InvalidDataException or FormatException, error?.ToString());
    }

    [Fact]
    public void Scalar_limits_apply_to_text_depth_and_encoded_output()
    {
        const string Xml = "<Record><Code>1234567</Code></Record>";
        const string Json = """{"Record":{"Code":"1234567"}}""";
        var text = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default, new() { MaxTokenBytes = 6 });
        Assert.Throws<InvalidDataException>(() => Wire.ToJson(text, Xml));
        Assert.Throws<InvalidDataException>(() => Wire.ToJson(text, "<Record><Code>abc&amp;</Code></Record>"));
        var depth = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default, new() { MaxDepth = 1 });
        Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded, Assert.Throws<XmlProcessingException>(() => Wire.ToJson(depth, Xml)).FailureKind);
        Assert.Throws<InvalidOperationException>(() => Wire.ToXml(depth, Json));
        var small = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default, new() { MaxDocumentBytes = Xml.Length - 1 });
        Assert.Throws<InvalidOperationException>(() => Wire.ToXml(small, Json));
        var exact = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default, new() { MaxDocumentBytes = Xml.Length });
        Assert.Equal(Xml, Wire.ToXml(exact, Json));
    }

    [Fact]
    public async Task A_token_larger_than_the_pipe_pause_threshold_makes_progress()
    {
        var map = new XmlJsonTranscoder();
        string xml = "<r>" + new string('x', 140_000) + " &amp; é</r>";
        byte[] original = Encoding.UTF8.GetBytes(xml);
        byte[] expected = Encoding.UTF8.GetBytes(Wire.ToJson(map, xml));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        Assert.Equal(expected, await Transcode(map, original, 71_000, true, timeout.Token));
        Assert.Equal(original, await Transcode(map, expected, 71_000, false, timeout.Token));
    }

    [Fact]
    public async Task Results_are_available_while_source_is_open_and_backpressure_can_be_canceled()
    {
        var map = XmlJsonTranscoder.FromContext<Order>(WireContext.Default);
        var input = new Pipe();
        var output = new Pipe(new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        using var canceled = new CancellationTokenSource();
        Task pump = map.XmlToJsonAsync(input.Reader, output.Writer, canceled.Token);
        await input.Writer.WriteAsync("<r:Order xmlns:r='urn:order'><Tag>1</Tag>"u8.ToArray(), timeout.Token);
        ReadResult first = await output.Reader.ReadAsync(timeout.Token);
        Assert.Contains("\"Tag\":[1", Encoding.UTF8.GetString(first.Buffer.ToArray()), StringComparison.Ordinal);
        Assert.False(pump.IsCompleted);
        canceled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => pump.WaitAsync(timeout.Token));
        output.Reader.AdvanceTo(first.Buffer.End);
        await input.Writer.CompleteAsync();
        await input.Reader.CompleteAsync();
        await output.Writer.CompleteAsync();
        await output.Reader.CompleteAsync();
    }

    [Fact]
    public async Task Streams_remain_usable_after_one_byte_reads()
    {
        var map = new XmlJsonTranscoder();
        byte[] input = "<r a='q'>😀&amp;x</r>"u8.ToArray();
        await using var xml = new FragmentStream(input);
        await using var json = new MemoryStream();
        await map.XmlToJsonAsync(xml, json);
        Assert.True(xml.CanRead);
        Assert.True(json.CanWrite);
        await using var next = new FragmentStream(json.ToArray());
        await using var result = new MemoryStream();
        await map.JsonToXmlAsync(next, result);
        Assert.True(next.CanRead);
        Assert.True(result.CanWrite);
        Assert.Equal("<r a=\"q\">😀&amp;x</r>", Encoding.UTF8.GetString(result.ToArray()));
    }

    [Fact]
    public async Task One_mapping_supports_concurrent_conversions_without_shared_state()
    {
        var map = XmlJsonTranscoder.FromContext<Order>(WireContext.Default);
        byte[] input = Encoding.UTF8.GetBytes(SchemaTests.Input);
        byte[] expected = Encoding.UTF8.GetBytes(Wire.ToJson(map, SchemaTests.Input));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await Task.WhenAll(Enumerable.Range(1, 24).Select(async split =>
            Assert.Equal(expected, await Transcode(map, input, split, true, timeout.Token))));
    }

    [Fact]
    public async Task Resource_limits_apply_before_and_across_stream_boundaries()
    {
        var shallow = new XmlJsonTranscoder(new() { MaxDepth = 1 });
        Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded, Assert.Throws<XmlProcessingException>(() => Wire.ToJson(shallow, "<x><y/></x>")).FailureKind);
        Assert.Throws<InvalidOperationException>(() => Wire.ToXml(shallow, """{"x":{"y":1}}"""));
        var small = new XmlJsonTranscoder(new() { MaxTokenBytes = 20 });
        await using var input = new FragmentStream(Encoding.UTF8.GetBytes("<r>" + new string('x', 50) + "</r>"));
        await using var output = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => small.XmlToJsonAsync(input, output));
        var limited = new XmlJsonTranscoder(new() { MaxDocumentBytes = 16 });
        await using var json = new FragmentStream("""{"r":"12345678901234567890"}"""u8.ToArray());
        await Assert.ThrowsAsync<InvalidDataException>(() => limited.JsonToXmlAsync(json, output));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Adjacent_records_match_the_token_path_and_every_split(bool wrapped)
    {
        var map = XmlJsonTranscoder.FromContext<Report>(SimpleContext.Default);
        const string Rows = "<R><Id>1</Id><Name>A &amp; B</Name><Cost>0.125</Cost></R>" +
            "<R><Id>2</Id><Name>Tea</Name><Cost>2.00</Cost></R>" +
            "<R><Name>é&lt;&amp;</Name><Id>3</Id><Cost>4</Cost></R>";
        string xml = "<Report>" + (wrapped ? "<Records>" + Rows + "</Records>" : Rows) + "</Report>";
        string json = Wire.ToJson(map, xml);
        string slow = xml.Replace("<Report>", "<Report xmlns:x='urn:unused'>", StringComparison.Ordinal);
        Assert.Equal(Wire.ToJson(map, slow), json);
        Assert.Equal(xml, Wire.ToXml(map, json));
        byte[] input = Encoding.UTF8.GetBytes(xml);
        byte[] encoded = Encoding.UTF8.GetBytes(json);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        for (int split = 1; split < input.Length; split++)
            Assert.Equal(encoded, await Transcode(map, input, split, true, timeout.Token));
        for (int split = 1; split < encoded.Length; split++)
            Assert.Equal(input, await Transcode(map, encoded, split, false, timeout.Token));
    }

    [Theory]
    [InlineData("<R><Name>missing</Name></R>")]
    [InlineData("<R><Id>2</Id><Id>3</Id></R>")]
    [InlineData("<R><Id>2</Id><Name>x</Name><Cost>3</Cost><Name>duplicate</Name></R>")]
    [InlineData("<R xmlns='urn:unrelated'><Id>2</Id></R>")]
    [InlineData("<R><Id>2</Id></Wrong>")]
    [InlineData("<R><Id>2</Id><Cost>bad</Cost></R>")]
    public void Later_records_still_require_unique_valid_members(string bad)
    {
        var map = XmlJsonTranscoder.FromContext<Report>(SimpleContext.Default);
        const string Start = "<Report><R><Id>1</Id><Name>ok</Name><Cost>0.1</Cost></R>";
        var error = Xunit.Record.Exception(() => Wire.ToJson(map, Start + bad + "</Report>"));
        Assert.True(error is InvalidDataException or FormatException, error?.ToString());
    }

    [Fact]
    public void Ordered_JSON_members_keep_type_duplicate_and_escaping_checks()
    {
        var map = XmlJsonTranscoder.FromContext<Report>(SimpleContext.Default);
        const string Json = """{"Report":{"R":[{"Id":1,"Name":"A\u0026B","Cost":1.25e2},{"Id":2,"Name":"a\rb","Cost":-2.5}]}}""";
        Assert.Equal("<Report><R><Id>1</Id><Name>A&amp;B</Name><Cost>125</Cost></R>" +
            "<R><Id>2</Id><Name>a&#xD;b</Name><Cost>-2.5</Cost></R></Report>", Wire.ToXml(map, Json));
        Assert.Throws<InvalidDataException>(() => Wire.ToXml(map, """{"Report":{"R":[{"Id":1,"Id":2}]}}"""));
        Assert.Throws<InvalidDataException>(() => Wire.ToXml(map, """{"Report":{"R":[{"Id":1,"Name":true}]}}"""));
        Assert.Throws<InvalidDataException>(() => Wire.ToXml(map,
            """{"Report":{"R":[{"Id":1,"Name":"ok","Cost":79228162514264337593543950336}]}}"""));
        var shortToken = XmlJsonTranscoder.FromContext<Report>(SimpleContext.Default, new() { MaxTokenBytes = 6 });
        Assert.Throws<InvalidDataException>(() => Wire.ToXml(shortToken, """{"Report":{"R":[{"Id":1,"Name":"1234567"}]}}"""));
    }

    [Fact]
    public async Task Invalid_string_bytes_are_rejected_consistently_after_a_split()
    {
        var map = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default);
        byte[] json = """{"Record":{"Code":"x"}}"""u8.ToArray();
        json[Array.IndexOf(json, (byte)'x')] = 0xff;
        Assert.Throws<InvalidDataException>(() => map.JsonToXml(json, new ArrayBufferWriter<byte>()));
        await using var source = new FragmentStream(json);
        await using var sink = new MemoryStream();
        await Assert.ThrowsAsync<InvalidDataException>(() => map.JsonToXmlAsync(source, sink));
    }

    private static async Task<byte[]> Transcode(XmlJsonTranscoder map, byte[] bytes, int split, bool fromXml,
        CancellationToken cancellationToken)
    {
        var options = new PipeOptions(pauseWriterThreshold: 1, resumeWriterThreshold: 1, useSynchronizationContext: false);
        var input = new Pipe(options);
        var output = new Pipe(options);
        await using var destination = new MemoryStream();
        Task drain = output.Reader.CopyToAsync(destination, cancellationToken);
        Task pump = fromXml
            ? map.XmlToJsonAsync(input.Reader, output.Writer, cancellationToken)
            : map.JsonToXmlAsync(input.Reader, output.Writer, cancellationToken);
        Task producer = Produce();
        try
        {
            await pump;
        }
        finally
        {
            await input.Reader.CompleteAsync();
            await output.Writer.CompleteAsync();
            await Task.WhenAll(drain, producer);
            await output.Reader.CompleteAsync();
        }
        return destination.ToArray();

        async Task Produce()
        {
            await input.Writer.WriteAsync(bytes.AsMemory(0, split), cancellationToken);
            await input.Writer.WriteAsync(bytes.AsMemory(split), cancellationToken);
            await input.Writer.CompleteAsync();
        }
    }

    private sealed class FragmentStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            base.ReadAsync(buffer[..Math.Min(1, buffer.Length)], cancellationToken);
    }
}

[XmlRoot("Record")]
public sealed class SimpleRow
{
    public string Code { get; set; } = "";
    public string Name { get; set; } = "";
    public bool Flag { get; set; }
}

public sealed class Report
{
    [XmlElement("R", IsUnwrapped = true)]
    public List<ReportRow> Rows { get; set; } = [];
    [XmlArrayItem("R")]
    public List<ReportRow> Records { get; set; } = [];
}

public sealed class ReportRow
{
    [XmlRequired]
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public decimal Cost { get; set; }
}

[XmlSerializable(typeof(Report))]
[XmlSerializable(typeof(ReportRow))]
[XmlSerializable(typeof(SimpleRow))]
public sealed partial class SimpleContext : XmlSerializerContext;
