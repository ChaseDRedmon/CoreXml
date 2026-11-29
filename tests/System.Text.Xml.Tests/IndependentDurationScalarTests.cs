using System.Text;
using Xunit;
using Serializer = System.Text.Xml.XmlSerializer;

namespace SystemTextXml.Tests;

public sealed class IndependentDurationScalarTests
{
    // Literal wire/tick oracles, not serializer round trips or framework-generated expectations.
    // Retained authority: XsdDuration.cs SHA-256
    // 4266697b395969643d7ccb12a8989a6055d7f71a0050d4030930c5910516fe7c,
    // ToTimeSpan/TryParse; XmlConvert.cs ToString(TimeSpan)/ToTimeSpan,
    // SHA-256 05c769b440401b2f15f2bf2f9582be1ffa1e8b7f5dd820d72234bdb9cbbd9368.
    [Theory]
    [InlineData(0L, "PT0S")]
    [InlineData(1L, "PT0.0000001S")]
    [InlineData(-1L, "-PT0.0000001S")]
    [InlineData(1000000L, "PT0.1S")]
    [InlineData(1234567L, "PT0.1234567S")]
    [InlineData(10000000L, "PT1S")]
    [InlineData(-10000000L, "-PT1S")]
    [InlineData(600000000L, "PT1M")]
    [InlineData(36000000000L, "PT1H")]
    [InlineData(864000000000L, "P1D")]
    [InlineData(-864000000000L, "-P1D")]
    [InlineData(937845000000L, "P1DT2H3M4.5S")]
    [InlineData(-937845000000L, "-P1DT2H3M4.5S")]
    [InlineData(315360000000000L, "P365D")]
    [InlineData(long.MaxValue, "P10675199DT2H48M5.4775807S")]
    [InlineData(long.MinValue, "-P10675199DT2H48M5.4775808S")]
    public async Task Canonical_duration_has_literal_wire_and_tick_oracles(long ticks, string literal)
    {
        var value = new TimeSpan(ticks);
        string xml = "<TimeSpan>" + literal + "</TimeSpan>";
        Assert.Equal(xml, Serializer.Serialize(value));
        Assert.Equal(xml, Serializer.Serialize(value, typeof(TimeSpan)));
        Assert.Equal(xml, Serializer.Serialize<TimeSpan?>(value));
        Assert.Equal(Encoding.UTF8.GetBytes(xml), Serializer.SerializeToUtf8Bytes(value));
        using var output = new MemoryStream();
        Serializer.Serialize(output, value);
        Assert.Equal(Encoding.UTF8.GetBytes(xml), output.ToArray());
        Assert.True(output.CanWrite);

        Assert.Equal("<scalar a=\"" + literal + "\"><value>" + literal + "</value></scalar>",
            Serializer.Serialize(new IndependentScalarMembers<TimeSpan> { Attribute = value, Element = value }));
        Assert.Equal("<text>" + literal + "</text>",
            Serializer.Serialize(new IndependentScalarText<TimeSpan> { Value = value }));
        Assert.Equal("<List><Item>" + literal + "</Item></List>",
            Serializer.Serialize(new List<TimeSpan> { value }));
        await CheckReads(literal, ticks);
    }

    [Theory]
    [InlineData("P0D", 0L)]
    [InlineData("-PT0S", 0L)]
    [InlineData("P0Y0M0DT0H0M0S", 0L)]
    [InlineData(" \t\r\nPT1S \t\r\n", 10000000L)]
    [InlineData("PT01.5000S", 15000000L)]
    [InlineData("PT0.123456789S", 1234567L)]
    [InlineData("-PT0.123456789S", -1234567L)]
    [InlineData("PT0.99999999S", 9999999L)]
    [InlineData("PT0.00000009S", 0L)]
    [InlineData("-PT0.00000009S", 0L)]
    [InlineData("PT.5S", 5000000L)]
    [InlineData("-PT.5S", -5000000L)]
    [InlineData("PT1.S", 10000000L)]
    [InlineData("PT.S", 0L)]
    [InlineData("P1Y", 315360000000000L)]
    [InlineData("P1M", 25920000000000L)]
    [InlineData("P11M", 285120000000000L)]
    [InlineData("P12M", 315360000000000L)]
    [InlineData("P13M", 341280000000000L)]
    [InlineData("P24M", 630720000000000L)]
    [InlineData("P1Y13M", 656640000000000L)]
    [InlineData("-P13M", -341280000000000L)]
    [InlineData("PT25H", 900000000000L)]
    [InlineData("PT61M", 36600000000L)]
    [InlineData("PT90S", 900000000L)]
    [InlineData("P1DT25H", 1764000000000L)]
    public Task Legacy_spellings_truncate_fractions_and_fold_month_quotients(string literal, long ticks) =>
        CheckReads(literal, ticks);

    [Theory]
    [InlineData("")]
    [InlineData("P")]
    [InlineData("PT")]
    [InlineData("1:00:00")]
    [InlineData("+PT1S")]
    [InlineData("pt1s")]
    [InlineData("P1S")]
    [InlineData("PT1D")]
    [InlineData("P1DT")]
    [InlineData("PT1M1H")]
    [InlineData("PT1S1S")]
    [InlineData("PT1,5S")]
    [InlineData("PT1.5M")]
    [InlineData("PT-1S")]
    [InlineData("PT1 S")]
    [InlineData("P2147483648D")]
    public async Task Invalid_ordinary_duration_spellings_remain_FormatException(string literal)
    {
        string message = "The string '" + literal + "' is not a valid TimeSpan value.";
        Assert.Equal(message, Assert.Throws<FormatException>(() =>
            Serializer.Deserialize<TimeSpan>("<TimeSpan>" + literal + "</TimeSpan>")).Message);
        Assert.Throws<FormatException>(() => Serializer.Deserialize<IndependentScalarMembers<TimeSpan>>(
            "<scalar a='" + literal + "'><value>PT0S</value></scalar>"));
        Assert.Throws<FormatException>(() => Serializer.Deserialize<IndependentScalarText<TimeSpan>>(
            "<text>" + literal + "</text>"));
        using var scalar = Input("<TimeSpan>" + literal + "</TimeSpan>");
        Assert.Equal(message, (await Assert.ThrowsAsync<FormatException>(() =>
            Serializer.DeserializeAsync<TimeSpan>(scalar).AsTask())).Message);
        using var list = Input("<List><Item>" + literal + "</Item></List>");
        await using var items = Serializer.DeserializeAsyncEnumerable<TimeSpan>(list).GetAsyncEnumerator();
        await Assert.ThrowsAsync<FormatException>(() => items.MoveNextAsync().AsTask());
    }

    [Theory]
    [InlineData("P10675199DT2H48M5.4775808S")]
    [InlineData("-P10675199DT2H48M5.4775809S")]
    [InlineData("P10675200D")]
    [InlineData("-P10675200D")]
    public async Task Valid_duration_outside_TimeSpan_range_remains_OverflowException(string literal)
    {
        const string message = "Value 'Duration' was either too large or too small for TimeSpan.";
        Assert.Equal(message, Assert.Throws<OverflowException>(() =>
            Serializer.Deserialize<TimeSpan>("<TimeSpan>" + literal + "</TimeSpan>")).Message);
        Assert.Throws<OverflowException>(() => Serializer.Deserialize<TimeSpan?>(
            "<TimeSpan>" + literal + "</TimeSpan>"));
        Assert.Throws<OverflowException>(() => Serializer.Deserialize<IndependentScalarMembers<TimeSpan>>(
            "<scalar><value>" + literal + "</value></scalar>"));
        Assert.Throws<OverflowException>(() => Serializer.Deserialize<List<TimeSpan>>(
            "<List><Item>" + literal + "</Item></List>"));
        using var scalar = Input("<TimeSpan>" + literal + "</TimeSpan>");
        Assert.Equal(message, (await Assert.ThrowsAsync<OverflowException>(() =>
            Serializer.DeserializeAsync<TimeSpan>(scalar).AsTask())).Message);
        using var list = Input("<List><Item>" + literal + "</Item></List>");
        await using var items = Serializer.DeserializeAsyncEnumerable<TimeSpan>(list).GetAsyncEnumerator();
        await Assert.ThrowsAsync<OverflowException>(() => items.MoveNextAsync().AsTask());
    }

    [Fact]
    public async Task Nullable_duration_nil_is_distinct_from_zero_in_root_and_lists()
    {
        const string nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";
        string xml = "<TimeSpan" + nil + " />";
        Assert.Null(Serializer.Deserialize<TimeSpan?>(xml));
        using var scalar = Input(xml);
        Assert.Null(await Serializer.DeserializeAsync<TimeSpan?>(scalar));
        string listXml = "<List><Item" + nil + " /><Item>PT0S</Item><Item>-PT0.0000001S</Item></List>";
        TimeSpan?[] expected = { null, new TimeSpan(0), new TimeSpan(-1) };
        Assert.Equal(expected, Serializer.Deserialize<List<TimeSpan?>>(listXml));
        using var list = Input(listXml);
        var actual = new List<TimeSpan?>();
        await foreach (var item in Serializer.DeserializeAsyncEnumerable<TimeSpan?>(list)) actual.Add(item);
        Assert.Equal(expected, actual);
    }

    private static async Task CheckReads(string literal, long ticks)
    {
        string xml = "<TimeSpan>" + literal + "</TimeSpan>";
        var expected = new TimeSpan(ticks);
        Assert.Equal(ticks, Serializer.Deserialize<TimeSpan>(xml).Ticks);
        Assert.Equal(expected, Serializer.Deserialize(xml, typeof(TimeSpan)));
        Assert.Equal((TimeSpan?)expected, Serializer.Deserialize<TimeSpan?>(xml));
        Assert.Equal(ticks, Serializer.Deserialize<TimeSpan>(Encoding.UTF8.GetBytes(xml)).Ticks);
        using var sync = Input(xml);
        Assert.Equal(ticks, Serializer.Deserialize<TimeSpan>(sync).Ticks);
        Assert.True(sync.CanRead);
        var members = Serializer.Deserialize<IndependentScalarMembers<TimeSpan>>(
            "<scalar a='" + literal + "'><value>" + literal + "</value></scalar>")!;
        Assert.Equal(ticks, members.Attribute.Ticks);
        Assert.Equal(ticks, members.Element.Ticks);
        Assert.Equal(ticks, Serializer.Deserialize<IndependentScalarText<TimeSpan>>(
            "<text>" + literal + "</text>")!.Value.Ticks);
        string listXml = "<List><Item>" + literal + "</Item></List>";
        Assert.Equal(new[] { expected }, Serializer.Deserialize<List<TimeSpan>>(listXml));
        using var scalar = Input(xml);
        Assert.Equal(ticks, (await Serializer.DeserializeAsync<TimeSpan>(scalar)).Ticks);
        Assert.True(scalar.CanRead);
        using var list = Input(listXml);
        await using var items = Serializer.DeserializeAsyncEnumerable<TimeSpan>(list).GetAsyncEnumerator();
        Assert.True(await items.MoveNextAsync());
        Assert.Equal(ticks, items.Current.Ticks);
        Assert.False(await items.MoveNextAsync());
        Assert.True(list.CanRead);
    }

    private static MemoryStream Input(string xml) => new(Encoding.UTF8.GetBytes(xml));
}
