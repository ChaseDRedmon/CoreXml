using System.Buffers;
using System.IO.Pipelines;
using System.Text;
using CoreXml.Serialization;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Json.Tests;

public sealed partial class StreamingTests
{
    [Test]
    public void Json_assembly_uses_ConfigureAwaitOptions_for_Task_awaits()
    {
        var summary = AsyncMetadataInspector.InspectFile(typeof(XmlJsonTranscoder).Assembly.Location);
        (summary.OptionsTaskConfigureAwaitCount > 0).ShouldBeTrue("Expected Task.ConfigureAwait(ConfigureAwaitOptions) references in CoreXml.Json.");
        summary.BoolTaskConfigureAwaitCount.ShouldBe(0);
        summary.BoolTaskConfigureAwaitEntries.ShouldBeEmpty();
        AssertJsonAsyncLowering(summary);
    }

    private static partial void AssertJsonAsyncLowering(AsyncMetadataInspector.Summary summary);
    [TestCase(true)]
    [TestCase(false)]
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
            (await Transcode(map, input, split, true, timeout.Token)).ShouldBe(expected);
        for (int split = 1; split < expected.Length; split++)
            (await Transcode(map, expected, split, false, timeout.Token)).ShouldBe(restored);
    }
    [TestCase("<Code>abc</Code><Name>A &amp; B&#33;</Name><Flag>1</Flag>","abc","A & B!")]
    [TestCase("<Code></Code><Name>A<![CDATA[ & ]]>B<!--name--></Name><Flag>true</Flag>","","A & B")]
    [TestCase("<Code>abc</Code><Name>é😃&#xD;</Name><Flag>true</Flag>","abc","é😃\r")]
    [TestCase("<Code>abc</Code><Flag>true</Flag><Name>last</Name>","abc","last")]
    public async Task Complete_scalars_and_fallback_tokens_agree_at_every_boundary(string body, string code, string name)
    {
        var map = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default);
        string xml = "<Record>" + body + "</Record>";
        string json = Wire.ToJson(map, xml);
        using var document = System.Text.Json.JsonDocument.Parse(json);
        var record = document.RootElement.GetProperty("Record");
        record.GetProperty("Code").GetString().ShouldBe(code);
        record.GetProperty("Name").GetString().ShouldBe(name);
        record.GetProperty("Flag").GetBoolean().ShouldBeTrue();
        // A namespace binding on the parent forces the ordinary token path.
        Wire.ToJson(map, "<Record xmlns:p='urn:unused'>" + body + "</Record>").ShouldBe(json);
        byte[] bytes = Encoding.UTF8.GetBytes(xml);
        byte[] expected = Encoding.UTF8.GetBytes(json);
        string restored = Wire.ToXml(map, json);
        var independent = System.Xml.Linq.XElement.Parse(restored);
        independent.Element("Code")!.Value.ShouldBe(code);
        independent.Element("Name")!.Value.ShouldBe(name);
        independent.Element("Flag")!.Value.ShouldBe("true");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        for (int split = 1; split < bytes.Length; split++)
            (await Transcode(map, bytes, split, true, timeout.Token)).ShouldBe(expected);
        byte[] emitted = Encoding.UTF8.GetBytes(restored);
        for (int split = 1; split < expected.Length; split++)
            (await Transcode(map, expected, split, false, timeout.Token)).ShouldBe(emitted);
    }
    [TestCase("<Code>abc</Code><Code>abc</Code>")]
    [TestCase("<Code>abc</Wrong>")]
    [TestCase("<Code>abc]]></Code>")]
    [TestCase("<Code>abc&bad;</Code>")]
    [TestCase("<Code>abc&#0;</Code>")]
    [TestCase("<Code>abc</Code><Name xmlns='urn:other'>bad</Name>")]
    [TestCase("<Code>abc</Code><Flag>untrue</Flag>")]
    [TestCase("<Code>abc</Code><Name>bad\u0001</Name>")]
    public void Scalar_matching_preserves_validation(string body)
    {
        var map = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default);
        var error = TestRecord.Exception(() => Wire.ToJson(map, "<Record>" + body + "</Record>"));
        (error is InvalidDataException or FormatException).ShouldBeTrue(error?.ToString());
    }

    [Test]
    public void Scalar_limits_apply_to_text_depth_and_encoded_output()
    {
        const string Xml = "<Record><Code>1234567</Code></Record>";
        const string Json = """{"Record":{"Code":"1234567"}}""";
        var text = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default, new() { MaxTokenBytes = 6 });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(text, Xml));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(text, "<Record><Code>abc&amp;</Code></Record>"));
        var depth = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default, new() { MaxDepth = 1 });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(depth, Xml));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(depth, Json));
        var small = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default, new() { MaxDocumentBytes = Xml.Length - 1 });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(small, Json));
        var exact = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default, new() { MaxDocumentBytes = Xml.Length });
        Wire.ToXml(exact, Json).ShouldBe(Xml);
    }

    [Test]
    public async Task A_token_larger_than_the_pipe_pause_threshold_makes_progress()
    {
        var map = new XmlJsonTranscoder();
        string xml = "<r>" + new string('x', 140_000) + " &amp; é</r>";
        byte[] original = Encoding.UTF8.GetBytes(xml);
        byte[] expected = Encoding.UTF8.GetBytes(Wire.ToJson(map, xml));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        (await Transcode(map, original, 71_000, true, timeout.Token)).ShouldBe(expected);
        (await Transcode(map, expected, 71_000, false, timeout.Token)).ShouldBe(original);
    }

    [Test]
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
        Encoding.UTF8.GetString(first.Buffer.ToArray()).ShouldContain("\"Tag\":[1",Case.Sensitive);
        pump.IsCompleted.ShouldBeFalse();
        canceled.Cancel();
        await Should.ThrowAsync<OperationCanceledException>(() => pump.WaitAsync(timeout.Token));
        output.Reader.AdvanceTo(first.Buffer.End);
        await input.Writer.CompleteAsync();
        await input.Reader.CompleteAsync();
        await output.Writer.CompleteAsync();
        await output.Reader.CompleteAsync();
    }

    [Test]
    public async Task Streams_remain_usable_after_one_byte_reads()
    {
        var map = new XmlJsonTranscoder();
        byte[] input = "<r a='q'>😀&amp;x</r>"u8.ToArray();
        await using var xml = new FragmentStream(input);
        await using var json = new MemoryStream();
        await map.XmlToJsonAsync(xml, json);
        xml.CanRead.ShouldBeTrue();
        json.CanWrite.ShouldBeTrue();
        await using var next = new FragmentStream(json.ToArray());
        await using var result = new MemoryStream();
        await map.JsonToXmlAsync(next, result);
        next.CanRead.ShouldBeTrue();
        result.CanWrite.ShouldBeTrue();
        Encoding.UTF8.GetString(result.ToArray()).ShouldBe("<r a=\"q\">😀&amp;x</r>");
    }

    [Test]
    public async Task One_mapping_supports_concurrent_conversions_without_shared_state()
    {
        var map = XmlJsonTranscoder.FromContext<Order>(WireContext.Default);
        byte[] input = Encoding.UTF8.GetBytes(SchemaTests.Input);
        byte[] expected = Encoding.UTF8.GetBytes(Wire.ToJson(map, SchemaTests.Input));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        await Task.WhenAll(Enumerable.Range(1, 24).Select(async split =>
            (await Transcode(map, input, split, true, timeout.Token)).ShouldBe(expected)));
    }

    [Test]
    public async Task Resource_limits_apply_before_and_across_stream_boundaries()
    {
        var shallow = new XmlJsonTranscoder(new() { MaxDepth = 1 });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToJson(shallow, "<x><y/></x>"));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(shallow, """{"x":{"y":1}}"""));
        var small = new XmlJsonTranscoder(new() { MaxTokenBytes = 20 });
        await using var input = new FragmentStream(Encoding.UTF8.GetBytes("<r>" + new string('x', 50) + "</r>"));
        await using var output = new MemoryStream();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => small.XmlToJsonAsync(input, output));
        var limited = new XmlJsonTranscoder(new() { MaxDocumentBytes = 16 });
        await using var json = new FragmentStream("""{"r":"12345678901234567890"}"""u8.ToArray());
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => limited.JsonToXmlAsync(json, output));
    }
    [TestCase(true)]
    [TestCase(false)]
    public async Task Adjacent_records_match_the_token_path_and_every_split(bool wrapped)
    {
        var map = XmlJsonTranscoder.FromContext<Report>(SimpleContext.Default);
        const string Rows = "<R><Id>1</Id><Name>A &amp; B</Name><Cost>0.125</Cost></R>" +
            "<R><Id>2</Id><Name>Tea</Name><Cost>2.00</Cost></R>" +
            "<R><Name>é&lt;&amp;</Name><Id>3</Id><Cost>4</Cost></R>";
        string xml = "<Report>" + (wrapped ? "<Records>" + Rows + "</Records>" : Rows) + "</Report>";
        string json = Wire.ToJson(map, xml);
        string slow = xml.Replace("<Report>", "<Report xmlns:x='urn:unused'>", StringComparison.Ordinal);
        json.ShouldBe(Wire.ToJson(map, slow));
        Wire.ToXml(map, json).ShouldBe(xml);
        byte[] input = Encoding.UTF8.GetBytes(xml);
        byte[] encoded = Encoding.UTF8.GetBytes(json);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        for (int split = 1; split < input.Length; split++)
            (await Transcode(map, input, split, true, timeout.Token)).ShouldBe(encoded);
        for (int split = 1; split < encoded.Length; split++)
            (await Transcode(map, encoded, split, false, timeout.Token)).ShouldBe(input);
    }
    [TestCase("<R><Name>missing</Name></R>")]
    [TestCase("<R><Id>2</Id><Id>3</Id></R>")]
    [TestCase("<R><Id>2</Id><Name>x</Name><Cost>3</Cost><Name>duplicate</Name></R>")]
    [TestCase("<R xmlns='urn:unrelated'><Id>2</Id></R>")]
    [TestCase("<R><Id>2</Id></Wrong>")]
    [TestCase("<R><Id>2</Id><Cost>bad</Cost></R>")]
    public void Later_records_still_require_unique_valid_members(string bad)
    {
        var map = XmlJsonTranscoder.FromContext<Report>(SimpleContext.Default);
        const string Start = "<Report><R><Id>1</Id><Name>ok</Name><Cost>0.1</Cost></R>";
        var error = TestRecord.Exception(() => Wire.ToJson(map, Start + bad + "</Report>"));
        (error is InvalidDataException or FormatException).ShouldBeTrue(error?.ToString());
    }

    [Test]
    public void Ordered_JSON_members_keep_type_duplicate_and_escaping_checks()
    {
        var map = XmlJsonTranscoder.FromContext<Report>(SimpleContext.Default);
        const string Json = """{"Report":{"R":[{"Id":1,"Name":"A\u0026B","Cost":1.25e2},{"Id":2,"Name":"a\rb","Cost":-2.5}]}}""";
        Wire.ToXml(map, Json).ShouldBe("<Report><R><Id>1</Id><Name>A&amp;B</Name><Cost>125</Cost></R>" +
            "<R><Id>2</Id><Name>a&#xD;b</Name><Cost>-2.5</Cost></R></Report>");
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(map, """{"Report":{"R":[{"Id":1,"Id":2}]}}"""));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(map, """{"Report":{"R":[{"Id":1,"Name":true}]}}"""));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(map,
            """{"Report":{"R":[{"Id":1,"Name":"ok","Cost":79228162514264337593543950336}]}}"""));
        var shortToken = XmlJsonTranscoder.FromContext<Report>(SimpleContext.Default, new() { MaxTokenBytes = 6 });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => Wire.ToXml(shortToken, """{"Report":{"R":[{"Id":1,"Name":"1234567"}]}}"""));
    }

    [Test]
    public async Task Invalid_string_bytes_are_rejected_consistently_after_a_split()
    {
        var map = XmlJsonTranscoder.FromContext<SimpleRow>(SimpleContext.Default);
        byte[] json = """{"Record":{"Code":"x"}}"""u8.ToArray();
        json[Array.IndexOf(json, (byte)'x')] = 0xff;
        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => map.JsonToXml(json, new ArrayBufferWriter<byte>()));
        await using var source = new FragmentStream(json);
        await using var sink = new MemoryStream();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() => map.JsonToXmlAsync(source, sink));
    }

    [Test]
    public async Task Fast_path_handles_single_segment_documents_above_and_below_64_KiB()
    {
        var map = new XmlJsonTranscoder();
        string smallXml = "<r><a>1</a><b>two</b></r>";
        string largeXml = "<r>" + string.Concat(Enumerable.Range(0, 4_000).Select(static i => $"<i>item-{i:D4}-payload-data</i>")) + "</r>";

        foreach (string xml in new[] { smallXml, largeXml })
        {
            byte[] xmlBytes = Encoding.UTF8.GetBytes(xml);
            byte[] expectedJson = Encoding.UTF8.GetBytes(Wire.ToJson(map, xml));
            byte[] expectedRoundTrip = Encoding.UTF8.GetBytes(Wire.ToXml(map, Encoding.UTF8.GetString(expectedJson)));

            var xmlPipe = new SequencePipeReader(new ReadOnlySequence<byte>(xmlBytes));
            await using var jsonOut = new MemoryStream();
            await map.XmlToJsonAsync(xmlPipe, PipeWriter.Create(jsonOut));
            jsonOut.ToArray().ShouldBe(expectedJson);

            var jsonPipe = new SequencePipeReader(new ReadOnlySequence<byte>(expectedJson));
            await using var xmlOut = new MemoryStream();
            await map.JsonToXmlAsync(jsonPipe, PipeWriter.Create(xmlOut));
            xmlOut.ToArray().ShouldBe(expectedRoundTrip);
        }
    }

    [Test]
    public async Task Multi_segment_sequence_with_leading_empty_segment_matches_span_path()
    {
        var map = new XmlJsonTranscoder();
        string xml = "<r a='1'>hello &amp; world<c>😀</c><d>" + new string('z', 20_000) + "</d></r>";
        byte[] xmlBytes = Encoding.UTF8.GetBytes(xml);
        byte[] expectedJson = Encoding.UTF8.GetBytes(Wire.ToJson(map, xml));
        byte[] expectedXml = Encoding.UTF8.GetBytes(Wire.ToXml(map, Encoding.UTF8.GetString(expectedJson)));

        ReadOnlySequence<byte> xmlSequence = CreateLeadingEmptyMultiSegment(xmlBytes, 7, 13, 19, 1024, 9000);
        await using var jsonOut = new MemoryStream();
        await map.XmlToJsonAsync(new SequencePipeReader(xmlSequence), PipeWriter.Create(jsonOut));
        jsonOut.ToArray().ShouldBe(expectedJson);

        ReadOnlySequence<byte> jsonSequence = CreateLeadingEmptyMultiSegment(expectedJson, 5, 11, 29, 2048, 8192);
        await using var xmlOut = new MemoryStream();
        await map.JsonToXmlAsync(new SequencePipeReader(jsonSequence), PipeWriter.Create(xmlOut));
        xmlOut.ToArray().ShouldBe(expectedXml);
    }

    [Test]
    public async Task Pipe_and_span_paths_share_document_and_token_limits()
    {
        byte[] docXml = Encoding.UTF8.GetBytes("<root>" + new string('x', 70_000) + "</root>");
        var exactDoc = new XmlJsonTranscoder(new() { MaxDocumentBytes = docXml.Length, MaxTokenBytes = 100_000 });
        var smallDoc = new XmlJsonTranscoder(new() { MaxDocumentBytes = docXml.Length - 1, MaxTokenBytes = 100_000 });

        await using var okOut = new MemoryStream();
        await exactDoc.XmlToJsonAsync(new SequencePipeReader(new ReadOnlySequence<byte>(docXml)), PipeWriter.Create(okOut));
        okOut.ToArray().ShouldBe(Encoding.UTF8.GetBytes(Wire.ToJson(exactDoc, Encoding.UTF8.GetString(docXml))));

        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => smallDoc.XmlToJson(docXml, new ArrayBufferWriter<byte>()));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() =>
            smallDoc.XmlToJsonAsync(new SequencePipeReader(new ReadOnlySequence<byte>(docXml)), PipeWriter.Create(new MemoryStream())));

        byte[] tokenXml = Encoding.UTF8.GetBytes("<r>" + new string('t', 25_000) + "</r>");
        var exactToken = new XmlJsonTranscoder(new() { MaxTokenBytes = 25_000 });
        var smallToken = new XmlJsonTranscoder(new() { MaxTokenBytes = 24_999 });

        await using var tokenOut = new MemoryStream();
        await exactToken.XmlToJsonAsync(new SequencePipeReader(new ReadOnlySequence<byte>(tokenXml)), PipeWriter.Create(tokenOut));
        tokenOut.ToArray().ShouldBe(Encoding.UTF8.GetBytes(Wire.ToJson(exactToken, Encoding.UTF8.GetString(tokenXml))));

        ShouldlyTestExtensions.ShouldThrowExact<InvalidDataException>(() => smallToken.XmlToJson(tokenXml, new ArrayBufferWriter<byte>()));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<InvalidDataException>(() =>
            smallToken.XmlToJsonAsync(new SequencePipeReader(new ReadOnlySequence<byte>(tokenXml)), PipeWriter.Create(new MemoryStream())));
    }

    [Test]
    public async Task Fhir_bundle_reuses_entries_larger_than_4_KiB_without_cross_entry_leakage()
    {
        var map = XmlJsonTranscoder.ForFhirR4Directory(new() { MaxBufferedBytes = 16 * 1024 });
        string desc1 = new('A', 9_000);
        string desc2 = new('B', 8_500);
        string name3 = "C & <tag> " + new string('C', 6_000);
        string json =
            "{\"resourceType\":\"Bundle\",\"type\":\"searchset\",\"entry\":[" +
            "{\"resource\":{\"resourceType\":\"Location\",\"id\":\"l1\",\"description\":\"" + desc1 + "\"}}," +
            "{\"resource\":{\"resourceType\":\"Location\",\"id\":\"l2\",\"description\":\"" + desc2 + "\"}}," +
            "{\"resource\":{\"resourceType\":\"Location\",\"id\":\"l3\",\"name\":\"C & <tag> " + new string('C', 6_000) + "\"}}," +
            "{\"resource\":{\"resourceType\":\"Location\",\"id\":\"l4\",\"description\":\"short\"}}" +
            "]}";

        byte[] jsonBytes = Encoding.UTF8.GetBytes(json);
        await using var xmlStream = new MemoryStream();
        await map.JsonToXmlAsync(new SequencePipeReader(new ReadOnlySequence<byte>(jsonBytes)), PipeWriter.Create(xmlStream));

        byte[] xmlBytes = xmlStream.ToArray();
        string xml = Encoding.UTF8.GetString(xmlBytes);
        var doc = System.Xml.Linq.XElement.Parse(xml);
        System.Xml.Linq.XNamespace fhir = "http://hl7.org/fhir";
        var locations = doc.Elements(fhir + "entry").Select(e => e.Element(fhir + "resource")!.Element(fhir + "Location")!).ToList();
        locations.Count.ShouldBe(4);
        locations[0].Element(fhir + "description")!.Attribute("value")!.Value.ShouldBe(desc1);
        locations[1].Element(fhir + "description")!.Attribute("value")!.Value.ShouldBe(desc2);
        locations[2].Element(fhir + "name")!.Attribute("value")!.Value.ShouldBe(name3);
        locations[2].Element(fhir + "description").ShouldBeNull();
        locations[3].Element(fhir + "description")!.Attribute("value")!.Value.ShouldBe("short");
        locations[3].Element(fhir + "name").ShouldBeNull();

        await using var roundTripJson = new MemoryStream();
        await map.XmlToJsonAsync(new SequencePipeReader(new ReadOnlySequence<byte>(xmlBytes)), PipeWriter.Create(roundTripJson));
        var expectedNode = System.Text.Json.Nodes.JsonNode.Parse(json);
        var actualNode = System.Text.Json.Nodes.JsonNode.Parse(roundTripJson.ToArray());
        System.Text.Json.Nodes.JsonNode.DeepEquals(actualNode, expectedNode).ShouldBeTrue();
    }

    private static ReadOnlySequence<byte> CreateLeadingEmptyMultiSegment(byte[] data, params int[] chunkSizes)
    {
        var first = new BufferSegment(ReadOnlyMemory<byte>.Empty);
        BufferSegment last = first;
        int offset = 0;
        foreach (int size in chunkSizes)
        {
            if (offset >= data.Length) break;
            int len = Math.Min(size, data.Length - offset);
            last = last.Append(data.AsMemory(offset, len));
            offset += len;
        }

        if (offset < data.Length)
            last = last.Append(data.AsMemory(offset));

        return new ReadOnlySequence<byte>(first, 0, last, last.Memory.Length);
    }

    private sealed class SequencePipeReader(ReadOnlySequence<byte> sequence) : PipeReader
    {
        private ReadOnlySequence<byte> _remaining = sequence;
        private bool _completed;

        public override bool TryRead(out ReadResult result)
        {
            if (_completed)
            {
                result = new ReadResult(ReadOnlySequence<byte>.Empty, isCanceled: false, isCompleted: true);
                return false;
            }

            result = new ReadResult(_remaining, isCanceled: false, isCompleted: true);
            return true;
        }

        public override ValueTask<ReadResult> ReadAsync(CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled<ReadResult>(cancellationToken);

            return ValueTask.FromResult(new ReadResult(_remaining, isCanceled: false, isCompleted: true));
        }

        public override void AdvanceTo(SequencePosition consumed) =>
            _remaining = _remaining.Slice(consumed);

        public override void AdvanceTo(SequencePosition consumed, SequencePosition examined) =>
            _remaining = _remaining.Slice(consumed);

        public override void CancelPendingRead() { }

        public override void Complete(Exception? exception = null) => _completed = true;
    }

    private sealed class BufferSegment : ReadOnlySequenceSegment<byte>
    {
        public BufferSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public BufferSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new BufferSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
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
