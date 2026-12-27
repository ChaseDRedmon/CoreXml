using System.Buffers;
using System.Text;
using CoreXml.Serialization;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class TemporalScalarTripleCheckTests
{
    private const string TimeOnlyFormatError = "The XML value is not a valid TimeOnly.";
    private const string AllXsdFormatError = "The XML value is not a valid AllXsd value.";
    private const string DcNs = "http://schemas.datacontract.org/2004/07/System";
    [TestCase("24:01:00")]
    [TestCase("24:00:01")]
    [TestCase("24:00:00.00000001")]
    [TestCase("25:00:00")]
    [TestCase("99:00:00")]
    [TestCase("12:60:00")]
    [TestCase("12:99:00")]
    [TestCase("12:34:60")]
    [TestCase("12:34:99")]
    [TestCase("12:34:56.")]
    [TestCase("24:00:00.")]
    [TestCase("12:34:56Z")]
    [TestCase("24:00:00+00:00")]
    [TestCase("")]
    [TestCase("12:34")]
    [TestCase("12:34:56.12a")]
    public void TimeOnly_invalid_inputs_throw_uniform_message_and_fail_utf8_try_parse(string lexical)
    {
        FormatException ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ScalarCalendar.ParseTimeOnly(lexical));
        ex.Message.ShouldBe(TimeOnlyFormatError);

        ScalarCalendar.TryParseTimeOnlyUtf8(Encoding.UTF8.GetBytes(lexical), out _).ShouldBeFalse();

        string xml = "<TimeOnly>" + lexical + "</TimeOnly>";
        FormatException deserEx = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<TimeOnly>(xml));
        deserEx.Message.ShouldBe(TimeOnlyFormatError);
        FormatException utf8Ex = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<TimeOnly>(Encoding.UTF8.GetBytes(xml)));
        utf8Ex.Message.ShouldBe(TimeOnlyFormatError);
    }
    [TestCase("24:01:00")]
    [TestCase("24:00:01")]
    [TestCase("24:00:00.00000001")]
    [TestCase("25:00:00")]
    [TestCase("99:00:00")]
    [TestCase("12:60:00")]
    [TestCase("12:99:00")]
    [TestCase("12:34:60")]
    [TestCase("12:34:99")]
    [TestCase("12:34:56.")]
    [TestCase("24:00:00.")]
    [TestCase("2026-12-25T12:34:56.")]
    [TestCase("2026-12-25T24:01:00")]
    [TestCase("2026-12-25T24:00:01")]
    [TestCase("2026-12-25T24:00:00.00000001")]
    [TestCase("2026-12-25T25:00:00")]
    [TestCase("2026-12-25T99:00:00")]
    [TestCase("2026-12-25T12:60:00")]
    [TestCase("2026-12-25T12:99:00")]
    [TestCase("2026-12-25T12:34:60")]
    [TestCase("2026-12-25T12:34:99")]
    [TestCase("2026-12-25T12:34:56+00:60")]
    [TestCase("2026-12-25T12:34:56-12:99")]
    [TestCase("2026-12-25T12:34:56+14:01")]
    [TestCase("2026-12-25T12:34:56-14:01")]
    [TestCase("2026-12-25T12:34:56+25:00")]
    [TestCase("2026-00-15")]
    [TestCase("2026-13-15")]
    [TestCase("2026-01-00")]
    [TestCase("2025-02-29")]
    [TestCase("1900-02-29")]
    [TestCase("2100-02-29")]
    [TestCase("2026-04-31")]
    [TestCase("--02-30")]
    [TestCase("---32")]
    public void Out_of_range_and_malformed_calendar_values_are_rejected_across_utf16_and_utf8(string lexical)
    {
        FormatException dtEx = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ScalarCalendar.ParseDateTime(lexical));
        dtEx.Message.ShouldBe(AllXsdFormatError);
        ScalarCalendar.TryParseDateTimeUtf8(Encoding.UTF8.GetBytes(lexical), out _).ShouldBeFalse();
        ScalarCalendar.TryParseDateTimeOffsetUtf8(Encoding.UTF8.GetBytes(lexical), out _).ShouldBeFalse();
    }
    [TestCase("12:34:56.123456789",12,34,56,1234568L)]
    [TestCase("00:00:00.000000000",0,0,0,0L)]
    [TestCase("23:59:59.99999995",0,0,0,0L)]
    [TestCase("23:59:59.99999994",23,59,59,9999999L)]
    [TestCase("12:34:56.12345665",12,34,56,1234566L)]
    [TestCase("12:34:56.12345675",12,34,56,1234568L)]
    [TestCase("12:34:56.123456651",12,34,56,1234567L)]
    [TestCase("24:00:00",0,0,0,0L)]
    [TestCase("24:00:00.0",0,0,0,0L)]
    [TestCase("24:00:00.0000000000000",0,0,0,0L)]
    [TestCase("12:34:56.5",12,34,56,5000000L)]
    public async Task TimeOnly_utf8_and_utf16_parity_for_arbitrary_fractions_rounding_and_midnight_wrap(
        string lexical, int hour, int minute, int second, long fractionTicks)
    {
        TimeOnly expected = new TimeOnly(hour, minute, second).Add(TimeSpan.FromTicks(fractionTicks));

        ScalarCalendar.ParseTimeOnly(lexical).ShouldBe(expected);
        ScalarCalendar.ParseTimeOnly($" \t\r\n{lexical} \t\r\n").ShouldBe(expected);
        ScalarCalendar.TryParseTimeOnlyUtf8(Encoding.UTF8.GetBytes(lexical), out TimeOnly utf8Result).ShouldBeTrue();
        utf8Result.ShouldBe(expected);

        string xml = $"<TimeOnly> \t\r\n{lexical} \t\r\n</TimeOnly>";
        Serializer.Deserialize<TimeOnly>(xml).ShouldBe(expected);
        Serializer.Deserialize<TimeOnly>(Encoding.UTF8.GetBytes(xml)).ShouldBe(expected);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        (await Serializer.DeserializeAsync<TimeOnly>(stream)).ShouldBe(expected);
    }

    [Test]
    public void TimeOnly_very_long_fraction_does_not_overflow()
    {
        string longZero = "12:34:56." + new string('0', 200);
        string longRoundUp = "12:34:56.12345665" + new string('0', 200) + "1";
        TimeOnly expectedZero = new(12, 34, 56);
        TimeOnly expectedRoundUp = new TimeOnly(12, 34, 56).Add(TimeSpan.FromTicks(1234567));

        ScalarCalendar.ParseTimeOnly(longZero).ShouldBe(expectedZero);
        ScalarCalendar.TryParseTimeOnlyUtf8(Encoding.UTF8.GetBytes(longZero), out TimeOnly utf8Zero).ShouldBeTrue();
        utf8Zero.ShouldBe(expectedZero);

        ScalarCalendar.ParseTimeOnly(longRoundUp).ShouldBe(expectedRoundUp);
        ScalarCalendar.TryParseTimeOnlyUtf8(Encoding.UTF8.GetBytes(longRoundUp), out TimeOnly utf8RoundUp).ShouldBeTrue();
        utf8RoundUp.ShouldBe(expectedRoundUp);
    }
    [TestCase("0001-01-01T01:00:00+00:00",0,1,1,1,1,0,0,0L)]
    [TestCase("9999-12-31T20:00:00+00:00",0,9999,12,31,20,0,0,0L)]
    [TestCase("0001-01-01T00:00:00+00:00",0,1,1,1,0,0,0,0L)]
    [TestCase("9999-12-31T23:59:59.9999999+00:00",0,9999,12,31,23,59,59,9999999L)]
    [TestCase("2026-12-25T12:00:00Z",840,2026,12,26,2,0,0,0L)]
    [TestCase("2026-12-25T12:00:00Z",-840,2026,12,24,22,0,0,0L)]
    public void DataContract_DateTimeOffset_preserves_exact_utc_instant_near_boundaries(
        string dateTimeText, int offsetMinutes, int year, int month, int day, int hour, int minute, int second, long fractionTicks)
    {
        TimeSpan offset = TimeSpan.FromMinutes(offsetMinutes);
        DateTimeOffset expected = new DateTimeOffset(year, month, day, hour, minute, second, offset)
            .AddTicks(fractionTicks);

        string xml = $"<When><DateTime xmlns=\"{DcNs}\">{dateTimeText}</DateTime><OffsetMinutes xmlns=\"{DcNs}\">{offsetMinutes}</OffsetMinutes></When>";
        DateTimeOffset actual = ReadDataContractDateTimeOffset(xml);
        actual.ShouldBe(expected);
        actual.Offset.ShouldBe(expected.Offset);
        actual.UtcTicks.ShouldBe(expected.UtcTicks);
    }
    [TestCase("0001-01-01T00:00:00+01:00",0)]
    [TestCase("9999-12-31T23:59:59-01:00",0)]
    [TestCase("2026-12-25T12:00:00Z",841)]
    [TestCase("2026-12-25T12:00:00Z",-841)]
    [TestCase("2026-12-25T12:00:00Z",999999)]
    [TestCase("9999-12-31T23:59:59Z",60)]
    [TestCase("0001-01-01T00:00:00Z",-60)]
    public void DataContract_DateTimeOffset_rejects_utc_and_offset_overflows(string dateTimeText, int offsetMinutes)
    {
        string xml = $"<When><DateTime xmlns=\"{DcNs}\">{dateTimeText}</DateTime><OffsetMinutes xmlns=\"{DcNs}\">{offsetMinutes}</OffsetMinutes></When>";
        ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => ReadDataContractDateTimeOffset(xml));
    }

    [Test]
    public void DataContract_DateTimeOffset_rejects_out_of_range_inner_datetime_offset()
    {
        string xml = $"<When><DateTime xmlns=\"{DcNs}\">2026-12-25T12:00:00+14:01</DateTime><OffsetMinutes xmlns=\"{DcNs}\">0</OffsetMinutes></When>";
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ReadDataContractDateTimeOffset(xml));
    }
    [TestCase(-9223372036854775808L,"-P10675199DT2H48M5.4775808S")]
    [TestCase(9223372036854775807L,"P10675199DT2H48M5.4775807S")]
    [TestCase(0L,"PT0S")]
    [TestCase(-1L,"-PT0.0000001S")]
    [TestCase(-5000000L,"-PT0.5S")]
    public async Task TimeSpan_endpoints_and_negative_subsecond_round_trip_utf8_and_utf16(long ticks, string expectedWire)
    {
        var value = new TimeSpan(ticks);
        string formatted = ScalarDuration.Format(value);
        formatted.ShouldBe(expectedWire);
        ScalarDuration.Parse(formatted).ShouldBe(value);
        ScalarDuration.TryParseUtf8(Encoding.UTF8.GetBytes(formatted), out TimeSpan parsedUtf8).ShouldBeTrue();
        parsedUtf8.ShouldBe(value);

        string xml = Serializer.Serialize(value);
        xml.ShouldBe($"<TimeSpan>{expectedWire}</TimeSpan>");
        Serializer.Deserialize<TimeSpan>(xml).ShouldBe(value);
        Serializer.Deserialize<TimeSpan>(Encoding.UTF8.GetBytes(xml)).ShouldBe(value);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        (await Serializer.DeserializeAsync<TimeSpan>(stream)).ShouldBe(value);
    }

    [Test]
    public void Utf8XmlReader_TryGetTimeSpan_supports_oversized_multisegment_and_escaped_values()
    {
        string escapedOversized = "<d>PT" + new string('0', 140) + "&#x31;.5S</d>";
        byte[] escapedBytes = Encoding.UTF8.GetBytes(escapedOversized);
        var escapedReader = new Utf8XmlReader(escapedBytes);
        escapedReader.Read().ShouldBeTrue(); // <d>
        escapedReader.Read().ShouldBeTrue(); // text
        escapedReader.TryGetTimeSpan(out TimeSpan fromEscaped).ShouldBeTrue();
        fromEscaped.ShouldBe(TimeSpan.FromSeconds(1.5));

        ReadOnlySequence<byte> chunked = CreateChunkedSequence(escapedBytes, chunkSize: 1);
        var seqReader = new Utf8XmlReader(chunked);
        seqReader.Read().ShouldBeTrue(); // <d>
        seqReader.Read().ShouldBeTrue(); // text
        seqReader.TryGetTimeSpan(out TimeSpan fromSeq).ShouldBeTrue();
        fromSeq.ShouldBe(TimeSpan.FromSeconds(1.5));
    }

    [Test]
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
        reader.Read().ShouldBeTrue(); // <r>

        reader.TryReadDateTimeElement(dtElem, out DateTime dt).ShouldBeTrue();
        dt.ShouldBe(new DateTime(2026, 12, 25, 12, 34, 56, DateTimeKind.Utc));

        reader.TryReadDateTimeOffsetElement(dtoElem, out DateTimeOffset dto).ShouldBeTrue();
        dto.ShouldBe(new DateTimeOffset(2026, 12, 25, 12, 34, 56, TimeSpan.FromHours(2)));

        long consumedBeforeInvalid = reader.BytesConsumed;
        reader.TryReadDateTimeElement(dtElem, out _).ShouldBeFalse();
        reader.BytesConsumed.ShouldBe(consumedBeforeInvalid);
        reader.Read().ShouldBeTrue();
        reader.TokenType.ShouldBe(XmlTokenType.StartElement);
        reader.GetLocalName().ShouldBe("dt");
    }

    [Test]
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

        reader.Read().ShouldBeTrue(); // decl
        reader.Read().ShouldBeTrue(); // <r>

        reader.Read().ShouldBeTrue(); // <d>
        reader.Read().ShouldBeTrue(); // text
        reader.TryGetTimeSpan(out TimeSpan ts).ShouldBeTrue();
        ts.ShouldBe(TimeSpan.FromSeconds(1.5));
        reader.Read().ShouldBeTrue(); // </d>

        reader.Read().ShouldBeTrue(); // <dt>
        reader.Read().ShouldBeTrue(); // text
        reader.TryGetDateTime(out DateTime dt).ShouldBeTrue();
        dt.ShouldBe(new DateTime(2026, 12, 25, 12, 34, 56, DateTimeKind.Utc));
        reader.Read().ShouldBeTrue(); // </dt>

        reader.Read().ShouldBeTrue(); // <dto>
        reader.Read().ShouldBeTrue(); // text
        reader.TryGetDateTimeOffset(out DateTimeOffset dto).ShouldBeTrue();
        dto.ShouldBe(new DateTimeOffset(2026, 12, 25, 12, 34, 56, TimeSpan.FromHours(2)));
    }

    private static DateTimeOffset ReadDataContractDateTimeOffset(string xml)
    {
        using var reader = new CoreXml.Internal.Reader.Utf8CoreXmlReader(Encoding.UTF8.GetBytes(xml));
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
