using System.Globalization;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Serialization;
using System.Text.Xml.Serialization.Metadata;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class IndependentCalendarScalarTests
{
    // Independent literal/component oracles from retained runtime v10.0.8 contracts:
    // XsdDateTime.cs SHA-256 a3ed63f19f6921bd2df53bb7e0e0cca2893b0db50584eb28d11d804d019358c1
    // (calendar defaults/conversions 382-483; eight shapes/fractions 693-1054),
    // XmlConvert.cs SHA-256 05c769b440401b2f15f2bf2f9582be1ffa1e8b7f5dd820d72234bdb9cbbd9368
    // (RoundtripKind and DateTimeOffset 1210-1244), Strings.resx SHA-256
    // 0ea7f996cc8cebcc6421232fdb60b02a55d60351483fdb38057cb5fd2945601c.
    // Only the explicitly named interop test below uses framework XML conversion.
    [Theory]
    [InlineData("2024-02-29T12:34:56", 2024, 2, 29, 12, 34, 56)]
    [InlineData("12:34:56", 0, 1, 1, 12, 34, 56)]
    [InlineData("2024-02-29", 2024, 2, 29, 0, 0, 0)]
    [InlineData("2024-02", 2024, 2, 1, 0, 0, 0)]
    [InlineData("2024", 2024, 1, 1, 0, 0, 0)]
    [InlineData("--02-29", 1904, 2, 29, 0, 0, 0)]
    [InlineData("---15", -1, 1, 15, 0, 0, 0)]
    [InlineData("--06", -1, 6, 1, 0, 0, 0)]
    [InlineData("--06--", -1, 6, 1, 0, 0, 0)]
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
        Assert.Contains(dt.Ticks, new[] { Project(first).Ticks, Project(last).Ticks });
        Assert.Contains(runtime.Ticks, new[] { Project(first).Ticks, Project(last).Ticks });
        DateTimeKind kind = suffix.Length == 0 ? DateTimeKind.Unspecified
            : string.Equals(suffix, "Z", StringComparison.Ordinal) ? DateTimeKind.Utc : DateTimeKind.Local;
        Assert.Equal(kind, dt.Kind);
        Assert.Equal(kind, runtime.Kind);
        Assert.Contains(dto.Ticks, new[] { first.Ticks, last.Ticks });
        Assert.Equal(suffix.Length == 0 ? TimeZoneInfo.Local.GetUtcOffset(dto.DateTime) : offset, dto.Offset);
        Assert.Equal(DateTimeKind.Unspecified, dto.DateTime.Kind);
    }

    [Theory]
    [InlineData("", 0L, "2024-02-29T12:34:56Z")]
    [InlineData(".1", 1000000L, "2024-02-29T12:34:56.1Z")]
    [InlineData(".1234567", 1234567L, "2024-02-29T12:34:56.1234567Z")]
    [InlineData(".12345665", 1234566L, "2024-02-29T12:34:56.1234566Z")]
    [InlineData(".12345675", 1234568L, "2024-02-29T12:34:56.1234568Z")]
    [InlineData(".1234566500", 1234566L, "2024-02-29T12:34:56.1234566Z")]
    [InlineData(".1234566501", 1234567L, "2024-02-29T12:34:56.1234567Z")]
    [InlineData(".12345664", 1234566L, "2024-02-29T12:34:56.1234566Z")]
    [InlineData(".99999995", 10000000L, "2024-02-29T12:34:57Z")]
    public void Optional_fraction_rounds_to_ticks_ties_even_and_canonical_wire(
        string fraction, long ticks, string canonical)
    {
        DateTime expected = new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Utc).AddTicks(ticks);
        DateTime read = Serializer.Deserialize<DateTime>("<DateTime>2024-02-29T12:34:56" + fraction + "Z</DateTime>");
        AssertDate(expected, read);
        Assert.Equal("<DateTime>" + canonical + "</DateTime>", Serializer.Serialize(read));
        DateTimeOffset dto = Serializer.Deserialize<DateTimeOffset>(
            "<DateTimeOffset>2024-02-29T12:34:56" + fraction + "Z</DateTimeOffset>");
        AssertOffset(new DateTimeOffset(expected), dto);
        Assert.Equal("<DateTimeOffset>" + canonical + "</DateTimeOffset>", Serializer.Serialize(dto));
    }

    [Theory]
    [InlineData("2024-02-29T23:59:59.99999995Z", 2024, 3, 1)]
    [InlineData("2023-12-31T23:59:59.99999995Z", 2024, 1, 1)]
    public void Fraction_carry_crosses_calendar_boundaries(string text, int year, int month, int day)
    {
        DateTime expected = new(year, month, day, 0, 0, 0, DateTimeKind.Utc);
        AssertDate(expected, Serializer.Deserialize<DateTime>("<DateTime>" + text + "</DateTime>"));
        AssertOffset(new DateTimeOffset(expected), Serializer.Deserialize<DateTimeOffset>(
            "<DateTimeOffset>" + text + "</DateTimeOffset>"));
    }

    [Fact]
    public void Time_only_fraction_carry_projects_midnight_onto_today_not_tomorrow()
    {
        CheckParsed("23:59:59.99999995", now => new DateTime(now.Year, now.Month, now.Day), "", 0);
        CheckParsed("23:59:59.99999995", now => new DateTime(now.Year, now.Month, now.Day), "+05:30", 330);
        CheckParsed("12:34:56.125", now => new DateTime(now.Year, now.Month, now.Day, 12, 34, 56).AddTicks(1250000), "", 0);
    }

    [Theory]
    [InlineData(DateTimeKind.Unspecified, "2024-02-29T12:34:56.12")]
    [InlineData(DateTimeKind.Utc, "2024-02-29T12:34:56.12Z")]
    public void DateTime_output_has_literal_kind_and_trimmed_fraction(DateTimeKind kind, string text)
    {
        DateTime value = new DateTime(2024, 2, 29, 12, 34, 56, kind).AddTicks(1200000);
        CheckWire(value, "DateTime", text);
        AssertDate(value, Serializer.Deserialize<DateTime>("<DateTime>" + text + "</DateTime>"));
    }

    [Fact]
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

    [Theory]
    [InlineData(0, "Z")]
    [InlineData(330, "+05:30")]
    [InlineData(-210, "-03:30")]
    [InlineData(840, "+14:00")]
    [InlineData(-840, "-14:00")]
    public void DateTimeOffset_output_preserves_wall_clock_and_offset(int minutes, string suffix)
    {
        DateTimeOffset value = new(2024, 2, 29, 12, 34, 56, TimeSpan.FromMinutes(minutes));
        string text = "2024-02-29T12:34:56" + suffix;
        CheckWire(value, "DateTimeOffset", text);
        AssertOffset(value, Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>" + text + "</DateTimeOffset>"));
    }

    [Fact]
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
        Assert.Equal(wire, Serializer.Serialize(value));
        Assert.Equal(wire, Serializer.Serialize(value, options, info));
        foreach (var read in new[] { Serializer.Deserialize<IndependentCalendarModel>(wire)!, Serializer.Deserialize(wire, options, info)! })
        {
            AssertDate(value.Instant, read.Instant);
            AssertOffset(value.Offset, read.Offset);
        }
    }

    [Fact]
    public async Task Async_scalar_and_enumerable_reads_retain_independent_calendar_values()
    {
        await CheckAsync<DateTime>("DateTime", "2024-02-29T12:34:56.12345675Z", read =>
            AssertDate(new DateTime(2024, 2, 29, 12, 34, 56, DateTimeKind.Utc).AddTicks(1234568), read));
        await CheckAsync<DateTimeOffset>("DateTimeOffset", "2024-02-29T12:34:56+05:30", read =>
            AssertOffset(new DateTimeOffset(2024, 2, 29, 12, 34, 56, TimeSpan.FromMinutes(330)), read));
    }

    [Theory]
    [InlineData("2024-02-29T24:00:00")]
    [InlineData("2024-02-29T24:00:00.000000000")]
    public void End_of_day_rolls_to_next_date_before_applying_the_offset(string text)
    {
        CheckParsed(text, _ => new DateTime(2024, 3, 1), "", 0);
        CheckParsed(text, _ => new DateTime(2024, 3, 1), "Z", 0);
        CheckParsed(text, _ => new DateTime(2024, 3, 1), "-03:30", -210);
    }

    [Theory]
    [InlineData("2023-02-29")]
    [InlineData("1900-02-29")]
    [InlineData("2024-04-31")]
    [InlineData("2024-13-01")]
    [InlineData("0000-01-01")]
    [InlineData("--02-30")]
    [InlineData("---32")]
    [InlineData("2024-02-29T24:01:00")]
    [InlineData("2024-02-29T24:00:01")]
    [InlineData("2024-02-29T24:00:00.000000001")]
    [InlineData("2024-02-29T24:00:00.")]
    [InlineData("2024-02-29T12:60:00")]
    [InlineData("2024-02-29T12:34:60")]
    [InlineData("2024-02-29T12:34:56.")]
    public void Ordinary_invalid_calendar_values_throw_FormatException(string text)
    {
        var dtError = Assert.Throws<FormatException>(() => Serializer.Deserialize<DateTime>("<DateTime>" + text + "</DateTime>"));
        var dtoError = Assert.Throws<FormatException>(() => Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>" + text + "</DateTimeOffset>"));
        Assert.Equal("The string '" + text + "' is not a valid AllXsd value.", dtError.Message);
        Assert.Equal("The string '" + text + "' is not a valid AllXsd value.", dtoError.Message);
    }

    [Theory]
    [InlineData("0001-01-01T00:00:00Z", 1, 1, 1, 0, 0, 0, 0L)]
    [InlineData("9999-12-31T23:59:59.9999999Z", 9999, 12, 31, 23, 59, 59, 9999999L)]
    [InlineData("2000-02-29T00:00:00Z", 2000, 2, 29, 0, 0, 0, 0L)]
    public void Valid_calendar_endpoints_and_century_leap_day_have_exact_ticks(
        string text, int year, int month, int day, int hour, int minute, int second, long fraction)
    {
        DateTime expected = new DateTime(year, month, day, hour, minute, second, DateTimeKind.Utc).AddTicks(fraction);
        AssertDate(expected, Serializer.Deserialize<DateTime>("<DateTime>" + text + "</DateTime>"));
        AssertOffset(new DateTimeOffset(expected), Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>" + text + "</DateTimeOffset>"));
        CheckWire(expected, "DateTime", text);
        CheckWire(new DateTimeOffset(expected), "DateTimeOffset", text);
    }

    [Fact]
    public void Ordinary_calendar_boundary_exceptions_are_not_relabelled_as_format_errors()
    {
        const string carry = "9999-12-31T23:59:59.99999995Z";
        Assert.Throws<ArgumentOutOfRangeException>(() => Serializer.Deserialize<DateTime>("<DateTime>" + carry + "</DateTime>"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>" + carry + "</DateTimeOffset>"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>2024-02-29T12:34:56+14:01</DateTimeOffset>"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>0001-01-01T00:00:00+01:00</DateTimeOffset>"));
        Assert.Throws<ArgumentOutOfRangeException>(() => Serializer.Deserialize<DateTimeOffset>("<DateTimeOffset>9999-12-31T23:59:59-01:00</DateTimeOffset>"));
    }

    [Fact]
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
            Assert.False(ScalarCalendar.TryParseDateTimeUtf8(utf8, out _));
            Assert.False(ScalarCalendar.TryParseDateTimeOffsetUtf8(utf8, out _));
            Assert.False(XmlScalar.TryParseDateTimeOffset(utf8, TimeSpan.Zero, out _));
        }

        Assert.True(XmlScalar.TryParseDateTimeOffset("2024-02-29T12:34:56+14:00"u8, TimeSpan.Zero, out DateTimeOffset pos14));
        Assert.Equal(TimeSpan.FromHours(14), pos14.Offset);
        Assert.True(XmlScalar.TryParseDateTimeOffset("2024-02-29T12:34:56-14:00"u8, TimeSpan.Zero, out DateTimeOffset neg14));
        Assert.Equal(TimeSpan.FromHours(-14), neg14.Offset);

        Assert.True(XmlScalar.TryParseDateTimeOffset("0001-01-01T00:00:00"u8, TimeSpan.Zero, out DateTimeOffset minUtc));
        AssertOffset(new DateTimeOffset(1, 1, 1, 0, 0, 0, TimeSpan.Zero), minUtc);
        Assert.True(XmlScalar.TryParseDateTimeOffset("9999-12-31T23:59:59"u8, TimeSpan.Zero, out DateTimeOffset maxUtc));
        AssertOffset(new DateTimeOffset(9999, 12, 31, 23, 59, 59, TimeSpan.Zero), maxUtc);

        // Async deserialization falls back from TryParseDateTimeOffsetUtf8 to ScalarCalendar.Parse and preserves ArgumentOutOfRangeException.
        using var outOfRangeStream = new MemoryStream(Encoding.UTF8.GetBytes("<DateTimeOffset>2024-02-29T12:34:56+14:01</DateTimeOffset>"));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await Serializer.DeserializeAsync<DateTimeOffset>(outOfRangeStream));
    }

    [Fact]
    public void DateOnly_and_TimeOnly_keep_their_distinct_literal_wire_contracts()
    {
        var date = new DateOnly(2024, 2, 29);
        var time = new TimeOnly(12, 34, 56).Add(TimeSpan.FromTicks(1200000));
        CheckWire(date, "DateOnly", "2024-02-29");
        CheckWire(time, "TimeOnly", "12:34:56.1200000");
        Assert.Equal(date, Serializer.Deserialize<DateOnly>("<DateOnly>2024-02-29</DateOnly>"));
        Assert.Equal(time, Serializer.Deserialize<TimeOnly>("<TimeOnly>12:34:56.12</TimeOnly>"));
    }

    [Fact]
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
        Assert.Equal("<DateTime>" + dtText + "</DateTime>", Serializer.Serialize(expected));
        Assert.Equal("<DateTimeOffset>" + dtoText + "</DateTimeOffset>", Serializer.Serialize(expectedOffset));
    }

    private static void AssertDate(DateTime expected, DateTime actual)
    {
        Assert.Equal(expected.Ticks, actual.Ticks);
        Assert.Equal(expected.Kind, actual.Kind);
    }

    private static void AssertOffset(DateTimeOffset expected, DateTimeOffset actual)
    {
        // DateTimeOffset.Equals alone would hide a changed wall clock/offset at the same instant.
        Assert.Equal(expected.Ticks, actual.Ticks);
        Assert.Equal(expected.Offset, actual.Offset);
        Assert.Equal(expected.UtcTicks, actual.UtcTicks);
    }

    private static void CheckWire<T>(T value, string root, string text) where T : struct
    {
        string wire = "<" + root + ">" + text + "</" + root + ">";
        Assert.Equal(wire, Serializer.Serialize(value));
        Assert.Equal(wire, Serializer.Serialize(value, typeof(T)));
        Assert.Equal(Encoding.UTF8.GetBytes(wire), Serializer.SerializeToUtf8Bytes(value));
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
        Assert.Equal(1, count);
    }
}

[XmlRoot("calendar")]
public sealed class IndependentCalendarModel
{
    [XmlAttribute("instant")] public DateTime Instant { get; set; }
    [XmlElement("offset")] public DateTimeOffset Offset { get; set; }
}
