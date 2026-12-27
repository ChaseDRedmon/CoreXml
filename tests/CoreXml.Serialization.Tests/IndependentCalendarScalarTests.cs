using System.Globalization;
using System.Text;
using CoreXml;
using CoreXml.Serialization;
using CoreXml.Serialization.Metadata;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class IndependentCalendarScalarTests
{
    [TestCase("2024-02-29T12:34:56",2024,2,29,12,34,56)]
    [TestCase("12:34:56",0,1,1,12,34,56)]
    [TestCase("2024-02-29",2024,2,29,0,0,0)]
    [TestCase("2024-02",2024,2,1,0,0,0)]
    [TestCase("2024",2024,1,1,0,0,0)]
    [TestCase("--02-29",1904,2,29,0,0,0)]
    [TestCase("---15",-1,1,15,0,0,0)]
    [TestCase("--06",-1,6,1,0,0,0)]
    [TestCase("--06--",-1,6,1,0,0,0)]
    public void Eight_calendar_shapes_have_independent_defaults_kinds_and_offsets(
        string text, int year, int month, int day, int hour, int minute, int second)
    {
        // year 0 denotes today's date; -1 denotes this year, not 1904.
        DateTime Wall(DateTime now) => year == 0
            ? new DateTime(now.Year, now.Month, now.Day, hour, minute, second)
            : new DateTime(year == -1 ? now.Year : year, month, day, hour, minute, second);
        CheckParsed(text, Wall, "", 0);
        CheckParsed(text, Wall, "Z", 0);
        CheckParsed(text, Wall, "+00:00", 0);
        CheckParsed(text, Wall, "-00:00", 0);
        CheckParsed(text, Wall, "+05:30", 330);
        CheckParsed(text, Wall, "-03:30", -210);
    }

    private static void CheckParsed(string text, Func<DateTime, DateTime> wall, string suffix, int offsetMinutes)
    {
        // Bracket each batch: either captured date/year is valid across midnight/New Year.
        // Never use DateTime.Today's Local kind as the expected kind for an unzoned xs:time.
        DateTime before = DateTime.Now;
        string dtWire = "<DateTime>" + text + suffix + "</DateTime>";
        DateTime dt = Serializer.Deserialize<DateTime>(dtWire);
        DateTime runtime = (DateTime)Serializer.Deserialize(dtWire, typeof(DateTime))!;
        DateTimeOffset dto = Serializer.Deserialize<DateTimeOffset>(
            "<DateTimeOffset>" + text + suffix + "</DateTimeOffset>");
        DateTime after = DateTime.Now;
        DateTime first = wall(before), last = wall(after);
        TimeSpan offset = TimeSpan.FromMinutes(offsetMinutes);
        DateTime Project(DateTime value) => suffix.Length == 0 ? value
            : string.Equals(suffix, "Z", StringComparison.Ordinal) ? DateTime.SpecifyKind(value, DateTimeKind.Utc)
            : new DateTime(value.Ticks - offset.Ticks, DateTimeKind.Utc).ToLocalTime();
        (new[] { Project(first).Ticks, Project(last).Ticks }).ShouldContain(dt.Ticks);
        (new[] { Project(first).Ticks, Project(last).Ticks }).ShouldContain(runtime.Ticks);
        DateTimeKind kind = suffix.Length == 0 ? DateTimeKind.Unspecified
            : string.Equals(suffix, "Z", StringComparison.Ordinal) ? DateTimeKind.Utc : DateTimeKind.Local;
        dt.Kind.ShouldBe(kind);
        runtime.Kind.ShouldBe(kind);
        (new[] { first.Ticks, last.Ticks }).ShouldContain(dto.Ticks);
        dto.Offset.ShouldBe(suffix.Length == 0 ? TimeZoneInfo.Local.GetUtcOffset(dto.DateTime) : offset);
        dto.DateTime.Kind.ShouldBe(DateTimeKind.Unspecified);
    }
    [TestCase("",0L,"2024-02-29T12:34:56Z")]
    [TestCase(".1",1000000L,"2024-02-29T12:34:56.1Z")]
    [TestCase(".1234567",1234567L,"2024-02-29T12:34:56.1234567Z")]
    [TestCase(".12345665",1234566L,"2024-02-29T12:34:56.1234566Z")]
    [TestCase(".12345675",1234568L,"2024-02-29T12:34:56.1234568Z")]
    [TestCase(".1234566500",1234566L,"2024-02-29T12:34:56.1234566Z")]
    [TestCase(".1234566501",1234567L,"2024-02-29T12:34:56.1234567Z")]
    [TestCase(".12345664",1234566L,"2024-02-29T12:34:56.1234566Z")]
    [TestCase(".99999995",10000000L,"2024-02-29T12:34:57Z")]
    public void Optional_fraction_rounds_to_ticks_ties_even_and_canonical_wire(
        string fraction, long ticks, string canonical)
    {
        DateTime expected = new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Utc).AddTicks(ticks);
        DateTime read = Serializer.Deserialize<DateTime>("<DateTime>2024-02-29T12:34:56" + fraction + "Z</DateTime>");
        AssertDate(expected, read);
        Serializer.Serialize(read).ShouldBe("<DateTime>" + canonical + "</DateTime>");
        DateTimeOffset dto = Serializer.Deserialize<DateTimeOffset>(
            "<DateTimeOffset>2024-02-29T12:34:56" + fraction + "Z</DateTimeOffset>");
        AssertOffset(new DateTimeOffset(expected), dto);
        Serializer.Serialize(dto).ShouldBe("<DateTimeOffset>" + canonical + "</DateTimeOffset>");
    }
    [TestCase("2024-02-29T23:59:59.99999995Z",2024,3,1)]
    [TestCase("2023-12-31T23:59:59.99999995Z",2024,1,1)]
    public void Fraction_carry_crosses_calendar_boundaries(string text, int year, int month, int day)
    {
        DateTime expected = new(year, month, day, 0, 0, 0, DateTimeKind.Utc);
        AssertDate(expected, Serializer.Deserialize<DateTime>("<DateTime>" + text + "</DateTime>"));
        AssertOffset(new DateTimeOffset(expected), Serializer.Deserialize<DateTimeOffset>(
            "<DateTimeOffset>" + text + "</DateTimeOffset>"));
    }

    [Test]
    public void Time_only_fraction_carry_projects_midnight_onto_today_not_tomorrow()
    {
        CheckParsed("23:59:59.99999995", now => new DateTime(now.Year, now.Month, now.Day), "", 0);
        CheckParsed("23:59:59.99999995", now => new DateTime(now.Year, now.Month, now.Day), "+05:30", 330);
        CheckParsed("12:34:56.125", now => new DateTime(now.Year, now.Month, now.Day, 12, 34, 56).AddTicks(1250000), "", 0);
    }
    [TestCase(DateTimeKind.Unspecified,"2024-02-29T12:34:56.12")]
    [TestCase(DateTimeKind.Utc,"2024-02-29T12:34:56.12Z")]
    public void DateTime_output_has_literal_kind_and_trimmed_fraction(DateTimeKind kind, string text)
    {
        DateTime value = new DateTime(2024, 2, 29, 12, 34, 56, kind).AddTicks(1200000);
        CheckWire(value, "DateTime", text);
        AssertDate(value, Serializer.Deserialize<DateTime>("<DateTime>" + text + "</DateTime>"));
    }

    [Test]
    public void Local_output_uses_the_local_offset_not_Z_even_in_UTC()
    {
        DateTime value = new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Local).AddTicks(1);
        // Only the platform time-zone policy is dynamic; timestamp and suffix grammar are independent.
        TimeSpan offset = TimeZoneInfo.Local.GetUtcOffset(value);
        string suffix = (offset < TimeSpan.Zero ? "-" : "+")
            + Math.Abs((int)offset.TotalMinutes / 60).ToString("D2", CultureInfo.InvariantCulture)
            + ":" + Math.Abs(offset.Minutes).ToString("D2", CultureInfo.InvariantCulture);
        string text = "2024-02-29T12:34:56.0000001" + suffix;
        CheckWire(value, "DateTime", text);
        AssertDate(value, Serializer.Deserialize<DateTime>("<DateTime>" + text + "</DateTime>"));
    }
    [TestCase(0,"Z")]
    [TestCase(330,"+05:30")]
    [TestCase(-210,"-03:30")]
    [TestCase(840,"+14:00")]
    [TestCase(-840,"-14:00")]
    public void DateTimeOffset_output_preserves_wall_clock_and_offset(int minutes, string suffix)
    {
        DateTimeOffset value = new(2024, 2, 29, 12, 34, 56, TimeSpan.FromMinutes(minutes));
        string text = "2024-02-29T12:34:56" + suffix;
        CheckWire(value, "DateTimeOffset", text);
        AssertOffset(value, Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>" + text + "</DateTimeOffset>"));
    }

    [Test]
    public void Reflection_and_explicit_metadata_use_literal_attribute_and_element_calendar_values()
    {
        var value = new IndependentCalendarModel
        {
            Instant = new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Utc).AddTicks(1200000),
            Offset = new DateTimeOffset(2024, 3, 1, 1, 2, 3, TimeSpan.FromMinutes(-210))
        };
        const string wire = "<calendar instant=\"2024-02-29T12:34:56.12Z\"><offset>2024-03-01T01:02:03-03:30</offset></calendar>";
        var options = new XmlSerializerOptions { TypeInfoResolver = XmlTypeInfoResolver.Combine() };
        var info = new XmlTypeInfo<IndependentCalendarModel>("calendar", () => new(), [
            new XmlPropertyInfo("instant", typeof(DateTime), o => ((IndependentCalendarModel)o).Instant,
                (o, v) => ((IndependentCalendarModel)o).Instant = (DateTime)v!, XmlMemberKind.Attribute),
            new XmlPropertyInfo("offset", typeof(DateTimeOffset), o => ((IndependentCalendarModel)o).Offset,
                (o, v) => ((IndependentCalendarModel)o).Offset = (DateTimeOffset)v!)
        ]);
        Serializer.Serialize(value).ShouldBe(wire);
        Serializer.Serialize(value, options, info).ShouldBe(wire);
        foreach (var read in new[] { Serializer.Deserialize<IndependentCalendarModel>(wire)!, Serializer.Deserialize(wire, options, info)! })
        {
            AssertDate(value.Instant, read.Instant);
            AssertOffset(value.Offset, read.Offset);
        }
    }

    [Test]
    public async Task Async_scalar_and_enumerable_reads_retain_independent_calendar_values()
    {
        await CheckAsync<DateTime>("DateTime", "2024-02-29T12:34:56.12345675Z", read =>
            AssertDate(new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Utc).AddTicks(1234568), read));
        await CheckAsync<DateTimeOffset>("DateTimeOffset", "2024-02-29T12:34:56+05:30", read =>
            AssertOffset(new DateTimeOffset(2024, 2, 29, 12, 34, 56, TimeSpan.FromMinutes(330)), read));
    }
    [TestCase("2024-02-29T24:00:00")]
    [TestCase("2024-02-29T24:00:00.000000000")]
    public void End_of_day_rolls_to_next_date_before_applying_the_offset(string text)
    {
        CheckParsed(text, _ => new DateTime(2024, 3, 1), "", 0);
        CheckParsed(text, _ => new DateTime(2024, 3, 1), "Z", 0);
        CheckParsed(text, _ => new DateTime(2024, 3, 1), "-03:30", -210);
    }
    [TestCase("2023-02-29")]
    [TestCase("1900-02-29")]
    [TestCase("2024-04-31")]
    [TestCase("2024-13-01")]
    [TestCase("0000-01-01")]
    [TestCase("--02-30")]
    [TestCase("---32")]
    [TestCase("2024-02-29T24:01:00")]
    [TestCase("2024-02-29T24:00:01")]
    [TestCase("2024-02-29T24:00:00.000000001")]
    [TestCase("2024-02-29T24:00:00.")]
    [TestCase("2024-02-29T12:60:00")]
    [TestCase("2024-02-29T12:34:60")]
    [TestCase("2024-02-29T12:34:56.")]
    public void Ordinary_invalid_calendar_values_throw_FormatException(string text)
    {
        var dtError = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<DateTime>("<DateTime>" + text + "</DateTime>"));
        var dtoError = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>" + text + "</DateTimeOffset>"));
        dtError.Message.ShouldBe("The XML value is not a valid AllXsd value.");
        dtoError.Message.ShouldBe("The XML value is not a valid AllXsd value.");
    }
    [TestCase("0001-01-01T00:00:00Z",1,1,1,0,0,0,0L)]
    [TestCase("9999-12-31T23:59:59.9999999Z",9999,12,31,23,59,59,9999999L)]
    [TestCase("2000-02-29T00:00:00Z",2000,2,29,0,0,0,0L)]
    public void Valid_calendar_endpoints_and_century_leap_day_have_exact_ticks(
        string text, int year, int month, int day, int hour, int minute, int second, long fraction)
    {
        DateTime expected = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc).AddTicks(fraction);
        AssertDate(expected, Serializer.Deserialize<DateTime>("<DateTime>" + text + "</DateTime>"));
        AssertOffset(new DateTimeOffset(expected), Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>" + text + "</DateTimeOffset>"));
        CheckWire(expected, "DateTime", text);
        CheckWire(new DateTimeOffset(expected), "DateTimeOffset", text);
    }

    [Test]
    public void Ordinary_calendar_boundary_exceptions_are_not_relabelled_as_format_errors()
    {
        const string carry = "9999-12-31T23:59:59.99999995Z";
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => Serializer.Deserialize<DateTime>("<DateTime>" + carry + "</DateTime>"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>" + carry + "</DateTimeOffset>"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>2024-02-29T12:34:56+14:01</DateTimeOffset>"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>0001-01-01T00:00:00+01:00</DateTimeOffset>"));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>9999-12-31T23:59:59-01:00</DateTimeOffset>"));
    }

    [Test]
    public async Task Utf8_calendar_try_parse_rejects_invalid_timezone_bounds_and_preserves_serializer_async_contract()
    {
        foreach (string bad in new[]
        {
            "2024-02-29T12:34:56+00:60",
            "2024-02-29T12:34:56-00:60",
            "2024-02-29T12:34:56+12:99",
            "2024-02-29T12:34:56+14:01",
            "2024-02-29T12:34:56-14:01",
            "2024-02-29T12:34:56+15:00",
        })
        {
            byte[] utf8 = Encoding.UTF8.GetBytes(bad);
            ScalarCalendar.TryParseDateTimeUtf8(utf8, out _).ShouldBeFalse();
            ScalarCalendar.TryParseDateTimeOffsetUtf8(utf8, out _).ShouldBeFalse();
            XmlScalar.TryParseDateTimeOffset(utf8, TimeSpan.Zero, out _).ShouldBeFalse();
        }

        XmlScalar.TryParseDateTimeOffset("2024-02-29T12:34:56+14:00"u8, TimeSpan.Zero, out DateTimeOffset pos14).ShouldBeTrue();
        pos14.Offset.ShouldBe(TimeSpan.FromHours(14));
        XmlScalar.TryParseDateTimeOffset("2024-02-29T12:34:56-14:00"u8, TimeSpan.Zero, out DateTimeOffset neg14).ShouldBeTrue();
        neg14.Offset.ShouldBe(TimeSpan.FromHours(-14));

        XmlScalar.TryParseDateTimeOffset("0001-01-01T00:00:00"u8, TimeSpan.Zero, out DateTimeOffset minUtc).ShouldBeTrue();
        AssertOffset(new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero), minUtc);
        XmlScalar.TryParseDateTimeOffset("9999-12-31T23:59:59"u8, TimeSpan.Zero, out DateTimeOffset maxUtc).ShouldBeTrue();
        AssertOffset(new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero), maxUtc);

        // Async deserialization falls back from TryParseDateTimeOffsetUtf8 to ScalarCalendar.Parse and preserves ArgumentOutOfRangeException.
        using var outOfRangeStream = new MemoryStream(Encoding.UTF8.GetBytes("<DateTimeOffset>2024-02-29T12:34:56+14:01</DateTimeOffset>"));
        await ShouldlyTestExtensions.ShouldThrowExactAsync<ArgumentOutOfRangeException>(async () => await Serializer.DeserializeAsync<DateTimeOffset>(outOfRangeStream));
    }

    [Test]
    public void DateOnly_and_TimeOnly_keep_their_distinct_literal_wire_contracts()
    {
        var date = new DateOnly(2024, 2, 29);
        var time = new TimeOnly(12, 34, 56).Add(TimeSpan.FromTicks(1200000));
        CheckWire(date, "DateOnly", "2024-02-29");
        CheckWire(time, "TimeOnly", "12:34:56.1200000");
        Serializer.Deserialize<DateOnly>("<DateOnly>2024-02-29</DateOnly>").ShouldBe(date);
        Serializer.Deserialize<TimeOnly>("<TimeOnly>12:34:56.12</TimeOnly>").ShouldBe(time);
    }

    [Test]
    public void Framework_is_an_independent_ordinary_interop_comparator_not_the_value_oracle()
    {
        const string dtText = "2024-02-29T12:34:56.12Z";
        const string dtoText = "2024-02-29T12:34:56+05:30";
        DateTime expected = new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Utc).AddTicks(1200000);
        DateTimeOffset expectedOffset = new(2024, 2, 29, 12, 34, 56, TimeSpan.FromMinutes(330));
        string dtWire = Serializer.Serialize(expected);
        string dtoWire = Serializer.Serialize(expectedOffset);
        AssertDate(expected, System.Xml.XmlConvert.ToDateTime(
            dtWire[10..^11], System.Xml.XmlDateTimeSerializationMode.RoundtripKind));
        AssertOffset(expectedOffset, System.Xml.XmlConvert.ToDateTimeOffset(dtoWire[16..^17]));
        AssertDate(expected, Serializer.Deserialize<DateTime>("<DateTime>" + System.Xml.XmlConvert.ToString(expected, System.Xml.XmlDateTimeSerializationMode.RoundtripKind) + "</DateTime>"));
        AssertOffset(expectedOffset, Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>" + System.Xml.XmlConvert.ToString(expectedOffset) + "</DateTimeOffset>"));
        Serializer.Serialize(expected).ShouldBe("<DateTime>" + dtText + "</DateTime>");
        Serializer.Serialize(expectedOffset).ShouldBe("<DateTimeOffset>" + dtoText + "</DateTimeOffset>");
    }

    private static void AssertDate(DateTime expected, DateTime actual)
    {
        actual.Ticks.ShouldBe(expected.Ticks);
        actual.Kind.ShouldBe(expected.Kind);
    }

    private static void AssertOffset(DateTimeOffset expected, DateTimeOffset actual)
    {
        // DateTimeOffset.Equals alone would hide a changed wall clock/offset at the same instant.
        actual.Ticks.ShouldBe(expected.Ticks);
        actual.Offset.ShouldBe(expected.Offset);
        actual.UtcTicks.ShouldBe(expected.UtcTicks);
    }

    private static void CheckWire<T>(T value, string root, string text) where T : struct
    {
        string wire = "<" + root + ">" + text + "</" + root + ">";
        Serializer.Serialize(value).ShouldBe(wire);
        Serializer.Serialize(value, typeof(T)).ShouldBe(wire);
        Serializer.SerializeToUtf8Bytes(value).ShouldBe(Encoding.UTF8.GetBytes(wire));
    }

    private static async Task CheckAsync<T>(string root, string text, Action<T> check) where T : struct
    {
        using var scalar = new MemoryStream(Encoding.UTF8.GetBytes("<" + root + ">" + text + "</" + root + ">"));
        check(await Serializer.DeserializeAsync<T>(scalar));
        using var list = new MemoryStream(Encoding.UTF8.GetBytes("<List><Item>" + text + "</Item></List>"));
        int count = 0;
        await foreach (var item in Serializer.DeserializeAsyncEnumerable<T>(list))
        {
            check(item);
            count++;
        }
        count.ShouldBe(1);
    }
}

[XmlRoot("calendar")]
public sealed class IndependentCalendarModel
{
    [XmlAttribute("instant")] public DateTime Instant { get; set; }
    [XmlElement("offset")] public DateTimeOffset Offset { get; set; }
}
