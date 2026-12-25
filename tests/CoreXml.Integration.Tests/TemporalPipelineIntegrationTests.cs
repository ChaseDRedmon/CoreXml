using System.Buffers;
using System.IO.Pipelines;
using System.Runtime.Serialization;
using System.Text;
using CoreXml.Dom;
using CoreXml.Nodes;
using CoreXml.Serialization;
using Xunit;
using Serializer = CoreXml.XmlSerializer;

namespace CoreXml.Integration.Tests;

[XmlRoot("TemporalEnvelope")]
public sealed class TemporalEnvelope
{
    [XmlAttribute("at")]
    public DateTimeOffset AtAttr { get; set; }

    [XmlAttribute("date")]
    public DateOnly DateAttr { get; set; }

    [XmlAttribute("time")]
    public TimeOnly TimeAttr { get; set; }

    [XmlAttribute("span")]
    public TimeSpan SpanAttr { get; set; }

    [XmlElement("UtcTime")]
    public DateTime UtcTime { get; set; }

    [XmlElement("OffsetTime")]
    public DateTimeOffset OffsetTime { get; set; }

    [XmlElement("Date")]
    public DateOnly Date { get; set; }

    [XmlElement("Time")]
    public TimeOnly Time { get; set; }

    [XmlElement("Duration")]
    public TimeSpan Duration { get; set; }

    [XmlElement("TextTime")]
    public TemporalTextTime TextTime { get; set; } = new();

    [XmlElement("TextSpan")]
    public TemporalTextSpan TextSpan { get; set; } = new();

    [XmlElement("Times")]
    public List<TimeOnly> Times { get; set; } = [];

    [XmlElement("Spans")]
    public List<TimeSpan> Spans { get; set; } = [];
}

public sealed class TemporalTextTime
{
    [XmlText]
    public TimeOnly Value { get; set; }
}

public sealed class TemporalTextSpan
{
    [XmlText]
    public TimeSpan Value { get; set; }
}

[DataContract(Name = "DcTemporal", Namespace = "urn:stx:temporal:dc")]
public sealed class DataContractTemporalDto
{
    [DataMember(Order = 1)]
    public DateTimeOffset BoundaryMinNear { get; set; }

    [DataMember(Order = 2)]
    public DateTimeOffset BoundaryMaxNear { get; set; }

    [DataMember(Order = 3)]
    public TimeSpan NegativeSubSecond { get; set; }
}

[XmlSerializable(typeof(TemporalEnvelope))]
[XmlSerializable(typeof(TemporalTextTime))]
[XmlSerializable(typeof(TemporalTextSpan))]
public partial class TemporalIntegrationContext : XmlSerializerContext
{
}

public sealed class TemporalPipelineIntegrationTests
{
    private const string DcSystemNs = "http://schemas.datacontract.org/2004/07/System";

    private static TemporalEnvelope CreateSampleEnvelope() => new()
    {
        AtAttr = new DateTimeOffset(2026, 12, 25, 14, 30, 45, TimeSpan.FromHours(2)).AddTicks(1234567),
        DateAttr = new DateOnly(2024, 2, 29),
        TimeAttr = new TimeOnly(23, 59, 59).Add(TimeSpan.FromTicks(9999999)),
        SpanAttr = TimeSpan.FromTicks(-1),
        UtcTime = new DateTime(2026, 12, 25, 12, 30, 45, DateTimeKind.Utc).AddTicks(7654321),
        OffsetTime = new DateTimeOffset(1, 1, 1, 1, 0, 0, TimeSpan.Zero),
        Date = new DateOnly(9999, 12, 31),
        Time = new TimeOnly(12, 34, 56).Add(TimeSpan.FromTicks(1234568)),
        Duration = TimeSpan.MinValue,
        TextTime = new TemporalTextTime { Value = new TimeOnly(0, 0, 0) },
        TextSpan = new TemporalTextSpan { Value = TimeSpan.FromMilliseconds(-500) },
        Times =
        [
            TimeOnly.MinValue,
            new TimeOnly(12, 34, 56).Add(TimeSpan.FromTicks(5000000)),
            new TimeOnly(23, 59, 59).Add(TimeSpan.FromTicks(9999999)),
        ],
        Spans =
        [
            TimeSpan.MinValue,
            TimeSpan.FromTicks(-1),
            TimeSpan.FromMilliseconds(-500),
            TimeSpan.Zero,
            TimeSpan.MaxValue,
        ],
    };

    [Fact]
    public async Task Temporal_envelope_round_trips_across_all_tiers_including_call1_and_call2_reflection_sourcegen_pipe_and_nodes()
    {
        TemporalEnvelope original = CreateSampleEnvelope();
        var reflOptions = new XmlSerializerOptions();
        var genOptions = new XmlSerializerOptions { TypeInfoResolver = TemporalIntegrationContext.Default };

        // Call #1 (interpreted reflection) and Call #2 (compiled IL reflection)
        string reflXml1 = Serializer.Serialize(original, reflOptions);
        string reflXml2 = Serializer.Serialize(original, reflOptions);
        string genXml = Serializer.Serialize(original, TemporalIntegrationContext.Default);

        Assert.Equal(reflXml1, reflXml2);
        Assert.Equal(reflXml1, genXml);

        byte[] utf8 = Serializer.SerializeToUtf8Bytes(original, reflOptions);
        Assert.Equal(Encoding.UTF8.GetBytes(reflXml1), utf8);
        Assert.Equal(utf8, Serializer.SerializeToUtf8Bytes(original, TemporalIntegrationContext.Default));

        byte[] syncStreamBytes = SerializeToSyncStream(original, reflOptions);
        byte[] asyncStreamBytes = await SerializeToStreamAsync(original, reflOptions);
        byte[] pipeBytes = await SerializeToPipeAsync(original, reflOptions);
        Assert.Equal(utf8, syncStreamBytes);
        Assert.Equal(utf8, asyncStreamBytes);
        Assert.Equal(utf8, pipeBytes);

        // Call #1 interpreted + Call #2+ compiled reflection reads across span, chunked 1-byte sequence, sync/async stream, pipe, nodes, and DOM
        TemporalEnvelope? reflSpan1 = Serializer.Deserialize<TemporalEnvelope>(utf8.AsSpan(), reflOptions);
        TemporalEnvelope? reflSpan2 = Serializer.Deserialize<TemporalEnvelope>(utf8.AsSpan(), reflOptions);
        TemporalEnvelope? reflSeq1Byte = Serializer.Deserialize<TemporalEnvelope>(CreateChunkedSequence(utf8, 1), reflOptions);
        TemporalEnvelope? reflSyncStream = DeserializeFromSyncStream<TemporalEnvelope>(utf8, reflOptions);
        TemporalEnvelope? reflAsyncStream = await DeserializeFromStreamAsync<TemporalEnvelope>(utf8, reflOptions);
        TemporalEnvelope? reflPipe = await DeserializeFromChunkedPipeAsync<TemporalEnvelope>(utf8, 1, reflOptions);

        // Source-generated reads across span, chunked 1-byte sequence, sync/async stream, and pipe
        TemporalEnvelope? genSpan = Serializer.Deserialize<TemporalEnvelope>(utf8.AsSpan(), TemporalIntegrationContext.Default);
        TemporalEnvelope? genSeq1Byte = Serializer.Deserialize<TemporalEnvelope>(CreateChunkedSequence(utf8, 1), TemporalIntegrationContext.Default);
        TemporalEnvelope? genSyncStream = DeserializeFromSyncStream<TemporalEnvelope>(utf8, genOptions);
        TemporalEnvelope? genAsyncStream = await DeserializeFromStreamAsync<TemporalEnvelope>(utf8, genOptions);
        TemporalEnvelope? genPipe = await DeserializeFromChunkedPipeAsync<TemporalEnvelope>(utf8, 1, genOptions);

        // Nodes and DOM round-trips
        XmlElementNode reflNode = Serializer.SerializeToNode(original, reflOptions);
        XmlElementNode genNode = Serializer.SerializeToNode(original, TemporalIntegrationContext.Default);
        TemporalEnvelope? fromReflNode = reflNode.Deserialize<TemporalEnvelope>(reflOptions);
        TemporalEnvelope? fromGenNode = genNode.Deserialize<TemporalEnvelope>(TemporalIntegrationContext.Default);
        using XmlDocument dom = XmlDocument.Parse(utf8);
        TemporalEnvelope? fromDom = dom.RootElement.Deserialize<TemporalEnvelope>(reflOptions);

        TemporalEnvelope?[] candidates =
        [
            reflSpan1, reflSpan2, reflSeq1Byte, reflSyncStream, reflAsyncStream, reflPipe,
            genSpan, genSeq1Byte, genSyncStream, genAsyncStream, genPipe,
            fromReflNode, fromGenNode, fromDom
        ];

        foreach (TemporalEnvelope? candidate in candidates)
            AssertEnvelopeEqual(original, candidate);
    }

    [Fact]
    public async Task Arbitrary_fraction_TimeOnly_and_invalid_temporal_inputs_behave_consistently_across_tiers()
    {
        var reflOptions = new XmlSerializerOptions();
        var genOptions = new XmlSerializerOptions { TypeInfoResolver = TemporalIntegrationContext.Default };

        string validXml =
            "<TemporalEnvelope at=\"2026-12-25T12:34:56.123456789+00:00\" date=\"2024-02-29\" time=\"23:59:59.99999995\" span=\"-PT0.0000001S\">" +
            "<UtcTime>2026-12-25T12:34:56.123456789Z</UtcTime>" +
            "<OffsetTime>2026-12-25T12:34:56.123456789+02:00</OffsetTime>" +
            "<Date>2026-12-25</Date>" +
            "<Time>12:34:56.123456789</Time>" +
            "<Duration>-PT0.5S</Duration>" +
            "<TextTime>24:00:00.000000000</TextTime>" +
            "<TextSpan>PT0S</TextSpan>" +
            "<Times><Item>12:34:56.12345665</Item><Item>12:34:56.12345675</Item></Times>" +
            "<Spans><Item>-P10675199DT2H48M5.4775808S</Item></Spans>" +
            "</TemporalEnvelope>";
        byte[] validUtf8 = Encoding.UTF8.GetBytes(validXml);

        TemporalEnvelope?[] valid =
        [
            Serializer.Deserialize<TemporalEnvelope>(validUtf8.AsSpan(), reflOptions),
            Serializer.Deserialize<TemporalEnvelope>(CreateChunkedSequence(validUtf8, 1), reflOptions),
            await DeserializeFromStreamAsync<TemporalEnvelope>(validUtf8, reflOptions),
            await DeserializeFromChunkedPipeAsync<TemporalEnvelope>(validUtf8, 1, reflOptions),
            Serializer.Deserialize<TemporalEnvelope>(validUtf8.AsSpan(), TemporalIntegrationContext.Default),
            Serializer.Deserialize<TemporalEnvelope>(CreateChunkedSequence(validUtf8, 1), TemporalIntegrationContext.Default),
            await DeserializeFromStreamAsync<TemporalEnvelope>(validUtf8, genOptions),
            await DeserializeFromChunkedPipeAsync<TemporalEnvelope>(validUtf8, 1, genOptions),
        ];

        TimeOnly expectedRounded = new TimeOnly(12, 34, 56).Add(TimeSpan.FromTicks(1234568));
        TimeOnly expectedEven = new TimeOnly(12, 34, 56).Add(TimeSpan.FromTicks(1234566));
        foreach (TemporalEnvelope? env in valid)
        {
            Assert.NotNull(env);
            Assert.Equal(TimeOnly.MinValue, env.TimeAttr);
            Assert.Equal(expectedRounded, env.Time);
            Assert.Equal(TimeOnly.MinValue, env.TextTime.Value);
            Assert.Equal(expectedEven, env.Times[0]);
            Assert.Equal(expectedRounded, env.Times[1]);
            Assert.Equal(TimeSpan.MinValue, env.Spans[0]);
        }

        string[] invalidTimeOnly = ["24:01:00", "24:00:00.00000001", "12:34:56.", "12:34:60", "25:00:00"];
        foreach (string bad in invalidTimeOnly)
        {
            byte[] badUtf8 = Encoding.UTF8.GetBytes($"<TimeOnly>{bad}</TimeOnly>");
            FormatException exSpan = Assert.Throws<FormatException>(() => Serializer.Deserialize<TimeOnly>(badUtf8.AsSpan()));
            Assert.Equal("The XML value is not a valid TimeOnly.", exSpan.Message);
            FormatException exSeq = Assert.Throws<FormatException>(() => Serializer.Deserialize<TimeOnly>(CreateChunkedSequence(badUtf8, 1)));
            Assert.Equal("The XML value is not a valid TimeOnly.", exSeq.Message);
            FormatException exAsync = await Assert.ThrowsAsync<FormatException>(() => DeserializeFromStreamAsync<TimeOnly>(badUtf8, reflOptions));
            Assert.Equal("The XML value is not a valid TimeOnly.", exAsync.Message);
            FormatException exPipe = await Assert.ThrowsAsync<FormatException>(() => DeserializeFromChunkedPipeAsync<TimeOnly>(badUtf8, 1, reflOptions));
            Assert.Equal("The XML value is not a valid TimeOnly.", exPipe.Message);
        }
    }

    [Fact]
    public async Task DataContract_temporal_round_trips_and_rejects_overflows_across_span_sequence_and_stream()
    {
        XmlSerializerOptions dcOptions = DataContractXmlTypeInfoResolver.CreateOptions();
        var original = new DataContractTemporalDto
        {
            BoundaryMinNear = new DateTimeOffset(1, 1, 1, 1, 0, 0, TimeSpan.Zero),
            BoundaryMaxNear = new DateTimeOffset(9999, 12, 31, 20, 0, 0, TimeSpan.Zero),
            NegativeSubSecond = TimeSpan.FromTicks(-1),
        };

        byte[] utf8 = Serializer.SerializeToUtf8Bytes(original, dcOptions);
        DataContractTemporalDto?[] copies =
        [
            Serializer.Deserialize<DataContractTemporalDto>(utf8.AsSpan(), dcOptions),
            Serializer.Deserialize<DataContractTemporalDto>(CreateChunkedSequence(utf8, 1), dcOptions),
            DeserializeFromSyncStream<DataContractTemporalDto>(utf8, dcOptions),
            await DeserializeFromStreamAsync<DataContractTemporalDto>(utf8, dcOptions),
            await DeserializeFromChunkedPipeAsync<DataContractTemporalDto>(utf8, 1, dcOptions),
        ];

        foreach (DataContractTemporalDto? copy in copies)
        {
            Assert.NotNull(copy);
            Assert.Equal(original.BoundaryMinNear, copy.BoundaryMinNear);
            Assert.Equal(TimeSpan.Zero, copy.BoundaryMinNear.Offset);
            Assert.Equal(original.BoundaryMaxNear, copy.BoundaryMaxNear);
            Assert.Equal(TimeSpan.Zero, copy.BoundaryMaxNear.Offset);
            Assert.Equal(original.NegativeSubSecond, copy.NegativeSubSecond);
        }

        string overflowXml =
            $"<DcTemporal xmlns=\"urn:stx:temporal:dc\">" +
            $"<BoundaryMinNear><DateTime xmlns=\"{DcSystemNs}\">9999-12-31T23:59:59Z</DateTime><OffsetMinutes xmlns=\"{DcSystemNs}\">60</OffsetMinutes></BoundaryMinNear>" +
            $"<BoundaryMaxNear><DateTime xmlns=\"{DcSystemNs}\">9999-12-31T20:00:00Z</DateTime><OffsetMinutes xmlns=\"{DcSystemNs}\">0</OffsetMinutes></BoundaryMaxNear>" +
            $"<NegativeSubSecond>PT0S</NegativeSubSecond>" +
            $"</DcTemporal>";
        byte[] overflowUtf8 = Encoding.UTF8.GetBytes(overflowXml);
        Assert.Throws<XmlProcessingException>(() => Serializer.Deserialize<DataContractTemporalDto>(overflowUtf8.AsSpan(), dcOptions));
        await Assert.ThrowsAsync<XmlProcessingException>(() => DeserializeFromStreamAsync<DataContractTemporalDto>(overflowUtf8, dcOptions));
    }

    [Fact]
    public void Utf8XmlWriter_and_Utf8XmlReader_round_trip_temporal_elements_including_oversized_escaped_values()
    {
        var dtElem = new XmlScalarElement("dt");
        var dtoElem = new XmlScalarElement("dto");
        DateTime expectedDt = new DateTime(2026, 12, 25, 12, 34, 56, DateTimeKind.Utc).AddTicks(1234567);
        DateTimeOffset expectedDto = new DateTimeOffset(2026, 12, 25, 12, 34, 56, TimeSpan.FromHours(2)).AddTicks(7654321);

        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(buffer))
        {
            writer.StartElement("r");
            writer.WriteScalarElement(dtElem, expectedDt);
            writer.WriteScalarElement(dtoElem, expectedDto);
            writer.EndElement();
            writer.Complete();
        }

        var reader = new Utf8XmlReader(buffer.WrittenSpan);
        Assert.True(reader.Read()); // <r>
        Assert.True(reader.TryReadDateTimeElement(dtElem, out DateTime actualDt));
        Assert.True(reader.TryReadDateTimeOffsetElement(dtoElem, out DateTimeOffset actualDto));
        Assert.Equal(expectedDt, actualDt);
        Assert.Equal(expectedDto, actualDto);

        string padding = new('0', 140);
        byte[] escaped = Encoding.UTF8.GetBytes(
            $"<r><dt>2026-12-25T12:34:56.{padding}&#x30;Z</dt>" +
            $"<dto>2026-12-25T12:34:56.{padding}&#x30;+02:00</dto>" +
            $"<d>PT{padding}&#x31;.5S</d></r>");
        var escReader = new Utf8XmlReader(escaped);
        Assert.True(escReader.Read()); // <r>
        Assert.True(escReader.TryReadDateTimeElement(dtElem, out DateTime escDt));
        Assert.True(escReader.TryReadDateTimeOffsetElement(dtoElem, out DateTimeOffset escDto));
        Assert.True(escReader.Read()); // <d>
        Assert.True(escReader.Read()); // text
        Assert.True(escReader.TryGetTimeSpan(out TimeSpan escTs));
        Assert.Equal(new DateTime(2026, 12, 25, 12, 34, 56, DateTimeKind.Utc), escDt);
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 12, 34, 56, TimeSpan.FromHours(2)), escDto);
        Assert.Equal(TimeSpan.FromSeconds(1.5), escTs);
    }

    private static void AssertEnvelopeEqual(TemporalEnvelope expected, TemporalEnvelope? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.AtAttr, actual.AtAttr);
        Assert.Equal(expected.AtAttr.Offset, actual.AtAttr.Offset);
        Assert.Equal(expected.DateAttr, actual.DateAttr);
        Assert.Equal(expected.TimeAttr, actual.TimeAttr);
        Assert.Equal(expected.SpanAttr, actual.SpanAttr);
        Assert.Equal(expected.UtcTime, actual.UtcTime);
        Assert.Equal(expected.UtcTime.Kind, actual.UtcTime.Kind);
        Assert.Equal(expected.OffsetTime, actual.OffsetTime);
        Assert.Equal(expected.OffsetTime.Offset, actual.OffsetTime.Offset);
        Assert.Equal(expected.Date, actual.Date);
        Assert.Equal(expected.Time, actual.Time);
        Assert.Equal(expected.Duration, actual.Duration);
        Assert.Equal(expected.TextTime.Value, actual.TextTime.Value);
        Assert.Equal(expected.TextSpan.Value, actual.TextSpan.Value);
        Assert.Equal(expected.Times, actual.Times);
        Assert.Equal(expected.Spans, actual.Spans);
    }

    private static byte[] SerializeToSyncStream<T>(T value, XmlSerializerOptions options)
    {
        using var ms = new MemoryStream();
        Serializer.Serialize(ms, value, options);
        return ms.ToArray();
    }

    private static async Task<byte[]> SerializeToStreamAsync<T>(T value, XmlSerializerOptions options)
    {
        using var ms = new MemoryStream();
        await Serializer.SerializeAsync(ms, value, options);
        return ms.ToArray();
    }

    private static async Task<byte[]> SerializeToPipeAsync<T>(T value, XmlSerializerOptions options)
    {
        var pipe = new Pipe();
        Task writeTask = Serializer.SerializeAsync(pipe.Writer, value, options)
            .ContinueWith(async t =>
            {
                await pipe.Writer.CompleteAsync(t.Exception?.GetBaseException());
                if (t.IsFaulted) throw t.Exception!.GetBaseException();
            }).Unwrap();

        using var ms = new MemoryStream();
        while (true)
        {
            ReadResult result = await pipe.Reader.ReadAsync();
            foreach (ReadOnlyMemory<byte> seg in result.Buffer)
                ms.Write(seg.Span);
            pipe.Reader.AdvanceTo(result.Buffer.End);
            if (result.IsCompleted) break;
        }
        await pipe.Reader.CompleteAsync();
        await writeTask;
        return ms.ToArray();
    }

    private static T? DeserializeFromSyncStream<T>(byte[] utf8, XmlSerializerOptions options)
    {
        using var ms = new MemoryStream(utf8, writable: false);
        return Serializer.Deserialize<T>(ms, options);
    }

    private static async Task<T?> DeserializeFromStreamAsync<T>(byte[] utf8, XmlSerializerOptions options)
    {
        using var ms = new MemoryStream(utf8, writable: false);
        return await Serializer.DeserializeAsync<T>(ms, options);
    }

    private static async Task<T?> DeserializeFromChunkedPipeAsync<T>(byte[] utf8, int chunkSize, XmlSerializerOptions options)
    {
        var pipe = new Pipe();
        Task feedTask = Task.Run(async () =>
        {
            for (int i = 0; i < utf8.Length; i += chunkSize)
            {
                int count = Math.Min(chunkSize, utf8.Length - i);
                Memory<byte> dest = pipe.Writer.GetMemory(count);
                utf8.AsSpan(i, count).CopyTo(dest.Span);
                pipe.Writer.Advance(count);
                await pipe.Writer.FlushAsync();
            }
            await pipe.Writer.CompleteAsync();
        });

        try
        {
            return await Serializer.DeserializeAsync<T>(pipe.Reader, options);
        }
        finally
        {
            await pipe.Reader.CompleteAsync();
            await feedTask;
        }
    }

    private static ReadOnlySequence<byte> CreateChunkedSequence(byte[] data, int chunkSize)
    {
        if (data.Length == 0)
            return ReadOnlySequence<byte>.Empty;
        ByteSegment? first = null;
        ByteSegment? current = null;
        for (int i = 0; i < data.Length; i += chunkSize)
        {
            int count = Math.Min(chunkSize, data.Length - i);
            var mem = new ReadOnlyMemory<byte>(data, i, count);
            if (first is null)
            {
                first = new ByteSegment(mem);
                current = first;
            }
            else
            {
                current = current!.Append(mem);
            }
        }
        return new ReadOnlySequence<byte>(first!, 0, current!, current!.Memory.Length);
    }

    private sealed class ByteSegment : ReadOnlySequenceSegment<byte>
    {
        public ByteSegment(ReadOnlyMemory<byte> memory) => Memory = memory;

        public ByteSegment Append(ReadOnlyMemory<byte> memory)
        {
            var next = new ByteSegment(memory) { RunningIndex = RunningIndex + Memory.Length };
            Next = next;
            return next;
        }
    }
}
