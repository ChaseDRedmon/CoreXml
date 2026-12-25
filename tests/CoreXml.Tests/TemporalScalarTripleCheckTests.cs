using System.Buffers;
using System.Text;
using CoreXml.Serialization;
using Xunit;
using Serializer = CoreXml.XmlSerializer;

namespace CoreXml.Tests;

public sealed class TemporalScalarTripleCheckTests
{
    private const string TimeOnlyFormatError = "The XML value is not a valid TimeOnly.";
    private const string AllXsdFormatError = "The XML value is not a valid AllXsd value.";
    private const string DcNs = "http://schemas.datacontract.org/2004/07/System";

    [Theory]
    [InlineData("24:01:00")]
    [InlineData("24:00:01")]
    [InlineData("24:00:00.00000001")]
    [InlineData("25:00:00")]
    [InlineData("99:00:00")]
    [InlineData("12:60:00")]
    [InlineData("12:99:00")]
    [InlineData("12:34:60")]
    [InlineData("12:34:99")]
    [InlineData("12:34:56.")]
    [InlineData("24:00:00.")]
    [InlineData("12:34:56Z")]
    [InlineData("24:00:00+00:00")]
    [InlineData("")]
    [InlineData("12:34")]
    [InlineData("12:34:56.12a")]
    public void TimeOnly_invalid_inputs_throw_uniform_message_and_fail_utf8_try_parse(string lexical)
    {
        FormatException ex = Assert.Throws<FormatException>(() => ScalarCalendar.ParseTimeOnly(lexical));
        Assert.Equal(TimeOnlyFormatError, ex.Message);

        Assert.False(ScalarCalendar.TryParseTimeOnlyUtf8(Encoding.UTF8.GetBytes(lexical), out _));

        string xml = "<TimeOnly>" + lexical + "</TimeOnly>";
        FormatException deserEx = Assert.Throws<FormatException>(() => Serializer.Deserialize<TimeOnly>(xml));
        Assert.Equal(TimeOnlyFormatError, deserEx.Message);
        FormatException utf8Ex = Assert.Throws<FormatException>(() => Serializer.Deserialize<TimeOnly>(Encoding.UTF8.GetBytes(xml)));
        Assert.Equal(TimeOnlyFormatError, utf8Ex.Message);
    }

    [Theory]
    [InlineData("24:01:00")]
    [InlineData("24:00:01")]
    [InlineData("24:00:00.00000001")]
    [InlineData("25:00:00")]
    [InlineData("99:00:00")]
    [InlineData("12:60:00")]
    [InlineData("12:99:00")]
    [InlineData("12:34:60")]
    [InlineData("12:34:99")]
    [InlineData("12:34:56.")]
    [InlineData("24:00:00.")]
    [InlineData("2026-12-25T12:34:56.")]
    [InlineData("2026-12-25T24:01:00")]
    [InlineData("2026-12-25T24:00:01")]
    [InlineData("2026-12-25T24:00:00.00000001")]
    [InlineData("2026-12-25T25:00:00")]
    [InlineData("2026-12-25T99:00:00")]
    [InlineData("2026-12-25T12:60:00")]
    [InlineData("2026-12-25T12:99:00")]
    [InlineData("2026-12-25T12:34:60")]
    [InlineData("2026-12-25T12:34:99")]
    [InlineData("2026-12-25T12:34:56+00:60")]
    [InlineData("2026-12-25T12:34:56-12:99")]
    [InlineData("2026-12-25T12:34:56+14:01")]
    [InlineData("2026-12-25T12:34:56-14:01")]
    [InlineData("2026-12-25T12:34:56+25:00")]
    [InlineData("2026-00-15")]
    [InlineData("2026-13-15")]
    [InlineData("2026-01-00")]
    [InlineData("2025-02-29")]
    [InlineData("1900-02-29")]
    [InlineData("2100-02-29")]
    [InlineData("2026-04-31")]
    [InlineData("--02-30")]
    [InlineData("---32")]
    public void Out_of_range_and_malformed_calendar_values_are_rejected_across_utf16_and_utf8(string lexical)
    {
        FormatException dtEx = Assert.Throws<FormatException>(() => ScalarCalendar.ParseDateTime(lexical));
        Assert.Equal(AllXsdFormatError, dtEx.Message);
        Assert.False(ScalarCalendar.TryParseDateTimeUtf8(Encoding.UTF8.GetBytes(lexical), out _));
        Assert.False(ScalarCalendar.TryParseDateTimeOffsetUtf8(Encoding.UTF8.GetBytes(lexical), out _));
    }

    [Theory]
    [InlineData("12:34:56.123456789", 12, 34, 56, 1234568L)]
    [InlineData("00:00:00.000000000", 0, 0, 0, 0L)]
    [InlineData("23:59:59.99999995", 0, 0, 0, 0L)]
    [InlineData("23:59:59.99999994", 23, 59, 59, 9999999L)]
    [InlineData("12:34:56.12345665", 12, 34, 56, 1234566L)]
    [InlineData("12:34:56.12345675", 12, 34, 56, 1234568L)]
    [InlineData("12:34:56.123456651", 12, 34, 56, 1234567L)]
    [InlineData("24:00:00", 0, 0, 0, 0L)]
    [InlineData("24:00:00.0", 0, 0, 0, 0L)]
    [InlineData("24:00:00.0000000000000", 0, 0, 0, 0L)]
    [InlineData("12:34:56.5", 12, 34, 56, 5000000L)]
    public async Task TimeOnly_utf8_and_utf16_parity_for_arbitrary_fractions_rounding_and_midnight_wrap(
        string lexical, int hour, int minute, int second, long fractionTicks)
    {
        TimeOnly expected = new TimeOnly(hour, minute, second).Add(TimeSpan.FromTicks(fractionTicks));

        Assert.Equal(expected, ScalarCalendar.ParseTimeOnly(lexical));
        Assert.Equal(expected, ScalarCalendar.ParseTimeOnly($" \t\r\n{lexical} \t\r\n"));
        Assert.True(ScalarCalendar.TryParseTimeOnlyUtf8(Encoding.UTF8.GetBytes(lexical), out TimeOnly utf8Result));
        Assert.Equal(expected, utf8Result);

        string xml = $"<TimeOnly> \t\r\n{lexical} \t\r\n</TimeOnly>";
        Assert.Equal(expected, Serializer.Deserialize<TimeOnly>(xml));
        Assert.Equal(expected, Serializer.Deserialize<TimeOnly>(Encoding.UTF8.GetBytes(xml)));
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        Assert.Equal(expected, await Serializer.DeserializeAsync<TimeOnly>(stream));
    }

    [Fact]
    public void TimeOnly_very_long_fraction_does_not_overflow()
    {
        string longZero = "12:34:56." + new string('0', 200);
        string longRoundUp = "12:34:56.12345665" + new string('0', 200) + "1";
        TimeOnly expectedZero = new(12, 34, 56);
        TimeOnly expectedRoundUp = new TimeOnly(12, 34, 56).Add(TimeSpan.FromTicks(1234567));

        Assert.Equal(expectedZero, ScalarCalendar.ParseTimeOnly(longZero));
        Assert.True(ScalarCalendar.TryParseTimeOnlyUtf8(Encoding.UTF8.GetBytes(longZero), out TimeOnly utf8Zero));
        Assert.Equal(expectedZero, utf8Zero);

        Assert.Equal(expectedRoundUp, ScalarCalendar.ParseTimeOnly(longRoundUp));
        Assert.True(ScalarCalendar.TryParseTimeOnlyUtf8(Encoding.UTF8.GetBytes(longRoundUp), out TimeOnly utf8RoundUp));
        Assert.Equal(expectedRoundUp, utf8RoundUp);
    }

    [Theory]
    [InlineData("0001-01-01T01:00:00+00:00", 0, 1, 1, 1, 1, 0, 0, 0L)]
    [InlineData("9999-12-31T20:00:00+00:00", 0, 9999, 12, 31, 20, 0, 0, 0L)]
    [InlineData("0001-01-01T00:00:00+00:00", 0, 1, 1, 1, 0, 0, 0, 0L)]
    [InlineData("9999-12-31T23:59:59.9999999+00:00", 0, 9999, 12, 31, 23, 59, 59, 9999999L)]
    [InlineData("2026-12-25T12:00:00Z", 840, 2026, 12, 26, 2, 0, 0, 0L)]
    [InlineData("2026-12-25T12:00:00Z", -840, 2026, 12, 24, 22, 0, 0, 0L)]
    public void DataContract_DateTimeOffset_preserves_exact_utc_instant_near_boundaries(
        string dateTimeText, int offsetMinutes, int year, int month, int day, int hour, int minute, int second, long fractionTicks)
    {
        TimeSpan offset = TimeSpan.FromMinutes(offsetMinutes);
        DateTimeOffset expected = new DateTimeOffset(year, month, day, hour, minute, second, offset)
            .AddTicks(fractionTicks);

        string xml = $"<When><DateTime xmlns=\"{DcNs}\">{dateTimeText}</DateTime><OffsetMinutes xmlns=\"{DcNs}\">{offsetMinutes}</OffsetMinutes></When>";
        DateTimeOffset actual = ReadDataContractDateTimeOffset(xml);
        Assert.Equal(expected, actual);
        Assert.Equal(expected.Offset, actual.Offset);
        Assert.Equal(expected.UtcTicks, actual.UtcTicks);
    }

    [Theory]
    [InlineData("0001-01-01T00:00:00+01:00", 0)]
    [InlineData("9999-12-31T23:59:59-01:00", 0)]
    [InlineData("2026-12-25T12:00:00Z", 841)]
    [InlineData("2026-12-25T12:00:00Z", -841)]
    [InlineData("2026-12-25T12:00:00Z", 999999)]
    [InlineData("9999-12-31T23:59:59Z", 60)]
    [InlineData("0001-01-01T00:00:00Z", -60)]
    public void DataContract_DateTimeOffset_rejects_utc_and_offset_overflows(string dateTimeText, int offsetMinutes)
    {
        string xml = $"<When><DateTime xmlns=\"{DcNs}\">{dateTimeText}</DateTime><OffsetMinutes xmlns=\"{DcNs}\">{offsetMinutes}</OffsetMinutes></When>";
        Assert.Throws<XmlProcessingException>(() => ReadDataContractDateTimeOffset(xml));
    }

    [Fact]
    public void DataContract_DateTimeOffset_rejects_out_of_range_inner_datetime_offset()
    {
        string xml = $"<When><DateTime xmlns=\"{DcNs}\">2026-12-25T12:00:00+14:01</DateTime><OffsetMinutes xmlns=\"{DcNs}\">0</OffsetMinutes></When>";
        Assert.Throws<FormatException>(() => ReadDataContractDateTimeOffset(xml));
    }

    [Theory]
    [InlineData(-9223372036854775808L, "-P10675199DT2H48M5.4775808S")]
    [InlineData(9223372036854775807L, "P10675199DT2H48M5.4775807S")]
    [InlineData(0L, "PT0S")]
    [InlineData(-1L, "-PT0.0000001S")]
    [InlineData(-5000000L, "-PT0.5S")]
    public async Task TimeSpan_endpoints_and_negative_subsecond_round_trip_utf8_and_utf16(long ticks, string expectedWire)
    {
        var value = new TimeSpan(ticks);
        string formatted = ScalarDuration.Format(value);
        Assert.Equal(expectedWire, formatted);
        Assert.Equal(value, ScalarDuration.Parse(formatted));
        Assert.True(ScalarDuration.TryParseUtf8(Encoding.UTF8.GetBytes(formatted), out TimeSpan parsedUtf8));
        Assert.Equal(value, parsedUtf8);

        string xml = Serializer.Serialize(value);
        Assert.Equal($"<TimeSpan>{expectedWire}</TimeSpan>", xml);
        Assert.Equal(value, Serializer.Deserialize<TimeSpan>(xml));
        Assert.Equal(value, Serializer.Deserialize<TimeSpan>(Encoding.UTF8.GetBytes(xml)));
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        Assert.Equal(value, await Serializer.DeserializeAsync<TimeSpan>(stream));
    }

    [Fact]
    public void Utf8XmlReader_TryGetTimeSpan_supports_oversized_multisegment_and_escaped_values()
    {
        string escapedOversized = "<d>PT" + new string('0', 140) + "&#x31;.5S</d>";
        byte[] escapedBytes = Encoding.UTF8.GetBytes(escapedOversized);
        var escapedReader = new Utf8XmlReader(escapedBytes);
        Assert.True(escapedReader.Read()); // <d>
        Assert.True(escapedReader.Read()); // text
        Assert.True(escapedReader.TryGetTimeSpan(out TimeSpan fromEscaped));
        Assert.Equal(TimeSpan.FromSeconds(1.5), fromEscaped);

        ReadOnlySequence<byte> chunked = CreateChunkedSequence(escapedBytes, chunkSize: 1);
        var seqReader = new Utf8XmlReader(chunked);
        Assert.True(seqReader.Read()); // <d>
        Assert.True(seqReader.Read()); // text
        Assert.True(seqReader.TryGetTimeSpan(out TimeSpan fromSeq));
        Assert.Equal(TimeSpan.FromSeconds(1.5), fromSeq);
    }

    [Fact]
    public void Utf8XmlReader_TryReadCalendarElements_support_oversized_escaped_values_and_rollback_on_invalid()
    {
        var dtElem = new XmlScalarElement("dt");
        var dtoElem = new XmlScalarElement("dto");
        string zeros = new('0', 140);
        string xml =
            $"<r><dt>2026-12-25T12:34:56.{zeros}&#x35;Z</dt>" +
            $"<dto>2026-12-25T12:34:56.{zeros}&#x35;+02:00</dto>" +
            $"<dt>2026-12-25T99:00:00.{zeros}&#x30;Z</dt></r>";
        byte[] bytes = Encoding.UTF8.GetBytes(xml);

        var reader = new Utf8XmlReader(bytes);
        Assert.True(reader.Read()); // <r>

        Assert.True(reader.TryReadDateTimeElement(dtElem, out DateTime dt));
        Assert.Equal(new DateTime(2026, 12, 25, 12, 34, 56, DateTimeKind.Utc), dt);

        Assert.True(reader.TryReadDateTimeOffsetElement(dtoElem, out DateTimeOffset dto));
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 12, 34, 56, TimeSpan.FromHours(2)), dto);

        long consumedBeforeInvalid = reader.BytesConsumed;
        Assert.False(reader.TryReadDateTimeElement(dtElem, out _));
        Assert.Equal(consumedBeforeInvalid, reader.BytesConsumed);
        Assert.True(reader.Read());
        Assert.Equal(XmlTokenType.StartElement, reader.TokenType);
        Assert.Equal("dt", reader.GetLocalName());
    }

    [Fact]
    public void Utf8XmlReader_trims_xml11_vertical_tab_and_form_feed_without_high_bytes()
    {
        byte[] xml = Encoding.UTF8.GetBytes(
            "<?xml version=\"1.1\"?><r>" +
            "<d>&#xB;PT1.5S&#xC;</d>" +
            "<dt>&#xB;2026-12-25T12:34:56Z&#xC;</dt>" +
            "<dto>&#xC;2026-12-25T12:34:56+02:00&#xB;</dto>" +
            "</r>");
        var options = new Utf8XmlReaderOptions { Version = XmlVersion.Xml11 };
        var reader = new Utf8XmlReader(xml, isFinalBlock: true, new Utf8XmlReaderState(options));

        Assert.True(reader.Read()); // decl
        Assert.True(reader.Read()); // <r>

        Assert.True(reader.Read()); // <d>
        Assert.True(reader.Read()); // text
        Assert.True(reader.TryGetTimeSpan(out TimeSpan ts));
        Assert.Equal(TimeSpan.FromSeconds(1.5), ts);
        Assert.True(reader.Read()); // </d>

        Assert.True(reader.Read()); // <dt>
        Assert.True(reader.Read()); // text
        Assert.True(reader.TryGetDateTime(out DateTime dt));
        Assert.Equal(new DateTime(2026, 12, 25, 12, 34, 56, DateTimeKind.Utc), dt);
        Assert.True(reader.Read()); // </dt>

        Assert.True(reader.Read()); // <dto>
        Assert.True(reader.Read()); // text
        Assert.True(reader.TryGetDateTimeOffset(out DateTimeOffset dto));
        Assert.Equal(new DateTimeOffset(2026, 12, 25, 12, 34, 56, TimeSpan.FromHours(2)), dto);
    }

    private static DateTimeOffset ReadDataContractDateTimeOffset(string xml)
    {
        using var reader = new CoreXml.Internal.Reader.XmlByteReader(Encoding.UTF8.GetBytes(xml));
        reader.MoveToContent();
        return DataContractDateTimeOffsetConverter.Instance.Read(reader, new XmlSerializerOptions());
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
