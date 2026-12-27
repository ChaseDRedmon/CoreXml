using System.Text;
using Serializer = CoreXml.XmlSerializer;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class IndependentDurationScalarTests
{
    [TestCase(0L,"PT0S")]
    [TestCase(1L,"PT0.0000001S")]
    [TestCase(-1L,"-PT0.0000001S")]
    [TestCase(1000000L,"PT0.1S")]
    [TestCase(1234567L,"PT0.1234567S")]
    [TestCase(10000000L,"PT1S")]
    [TestCase(-10000000L,"-PT1S")]
    [TestCase(600000000L,"PT1M")]
    [TestCase(36000000000L,"PT1H")]
    [TestCase(864000000000L,"P1D")]
    [TestCase(-864000000000L,"-P1D")]
    [TestCase(937845000000L,"P1DT2H3M4.5S")]
    [TestCase(-937845000000L,"-P1DT2H3M4.5S")]
    [TestCase(315360000000000L,"P365D")]
    [TestCase(long.MaxValue,"P10675199DT2H48M5.4775807S")]
    [TestCase(long.MinValue,"-P10675199DT2H48M5.4775808S")]
    public async Task Canonical_duration_has_literal_wire_and_tick_oracles(long ticks, string literal)
    {
        var value = new TimeSpan(ticks);
        string xml = "<TimeSpan>" + literal + "</TimeSpan>";
        Serializer.Serialize(value).ShouldBe(xml);
        Serializer.Serialize(value, typeof(TimeSpan)).ShouldBe(xml);
        Serializer.Serialize<TimeSpan?>(value).ShouldBe(xml);
        Serializer.SerializeToUtf8Bytes(value).ShouldBe(Encoding.UTF8.GetBytes(xml));
        using var output = new MemoryStream();
        Serializer.Serialize(output, value);
        output.ToArray().ShouldBe(Encoding.UTF8.GetBytes(xml));
        output.CanWrite.ShouldBeTrue();

        Serializer.Serialize(new IndependentScalarMembers<TimeSpan> { Attribute = value, Element = value }).ShouldBe("<scalar a=\"" + literal + "\"><value>" + literal + "</value></scalar>");
        Serializer.Serialize(new IndependentScalarText<TimeSpan> { Value = value }).ShouldBe("<text>" + literal + "</text>");
        Serializer.Serialize(new List<TimeSpan> { value }).ShouldBe("<List><Item>" + literal + "</Item></List>");
        await CheckReads(literal, ticks);
    }
    [TestCase("P0D",0L)]
    [TestCase("-PT0S",0L)]
    [TestCase("P0Y0M0DT0H0M0S",0L)]
    [TestCase(" \t\r\nPT1S \t\r\n",10000000L)]
    [TestCase("PT01.5000S",15000000L)]
    [TestCase("PT0.123456789S",1234567L)]
    [TestCase("-PT0.123456789S",-1234567L)]
    [TestCase("PT0.99999999S",9999999L)]
    [TestCase("PT0.00000009S",0L)]
    [TestCase("-PT0.00000009S",0L)]
    [TestCase("PT.5S",5000000L)]
    [TestCase("-PT.5S",-5000000L)]
    [TestCase("PT1.S",10000000L)]
    [TestCase("PT.S",0L)]
    [TestCase("P1Y",315360000000000L)]
    [TestCase("P1M",25920000000000L)]
    [TestCase("P11M",285120000000000L)]
    [TestCase("P12M",315360000000000L)]
    [TestCase("P13M",341280000000000L)]
    [TestCase("P24M",630720000000000L)]
    [TestCase("P1Y13M",656640000000000L)]
    [TestCase("-P13M",-341280000000000L)]
    [TestCase("PT25H",900000000000L)]
    [TestCase("PT61M",36600000000L)]
    [TestCase("PT90S",900000000L)]
    [TestCase("P1DT25H",1764000000000L)]
    public Task Legacy_spellings_truncate_fractions_and_fold_month_quotients(string literal, long ticks) =>
        CheckReads(literal, ticks);
    [TestCase("")]
    [TestCase("P")]
    [TestCase("PT")]
    [TestCase("1:00:00")]
    [TestCase("+PT1S")]
    [TestCase("pt1s")]
    [TestCase("P1S")]
    [TestCase("PT1D")]
    [TestCase("P1DT")]
    [TestCase("PT1M1H")]
    [TestCase("PT1S1S")]
    [TestCase("PT1,5S")]
    [TestCase("PT1.5M")]
    [TestCase("PT-1S")]
    [TestCase("PT1 S")]
    [TestCase("P2147483648D")]
    public async Task Invalid_ordinary_duration_spellings_remain_FormatException(string literal)
    {
        const string message = "The XML value is not a valid TimeSpan.";
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            Serializer.Deserialize<TimeSpan>("<TimeSpan>" + literal + "</TimeSpan>")).Message.ShouldBe(message);
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<IndependentScalarMembers<TimeSpan>>(
            "<scalar a='" + literal + "'><value>PT0S</value></scalar>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => Serializer.Deserialize<IndependentScalarText<TimeSpan>>(
            "<text>" + literal + "</text>"));
        using var scalar = Input("<TimeSpan>" + literal + "</TimeSpan>");
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() =>
            Serializer.DeserializeAsync<TimeSpan>(scalar).AsTask())).Message.ShouldBe(message);
        using var list = Input("<List><Item>" + literal + "</Item></List>");
        await using var items = Serializer.DeserializeAsyncEnumerable<TimeSpan>(list).GetAsyncEnumerator();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<FormatException>(() => items.MoveNextAsync().AsTask());
    }
    [TestCase("P10675199DT2H48M5.4775808S")]
    [TestCase("-P10675199DT2H48M5.4775809S")]
    [TestCase("P10675200D")]
    [TestCase("-P10675200D")]
    public async Task Valid_duration_outside_TimeSpan_range_remains_OverflowException(string literal)
    {
        const string message = "Value 'Duration' was either too large or too small for TimeSpan.";
        ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() =>
            Serializer.Deserialize<TimeSpan>("<TimeSpan>" + literal + "</TimeSpan>")).Message.ShouldBe(message);
        ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => Serializer.Deserialize<TimeSpan?>(
            "<TimeSpan>" + literal + "</TimeSpan>"));
        ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => Serializer.Deserialize<IndependentScalarMembers<TimeSpan>>(
            "<scalar><value>" + literal + "</value></scalar>"));
        ShouldlyTestExtensions.ShouldThrowExact<OverflowException>(() => Serializer.Deserialize<List<TimeSpan>>(
            "<List><Item>" + literal + "</Item></List>"));
        using var scalar = Input("<TimeSpan>" + literal + "</TimeSpan>");
        (await ShouldlyTestExtensions.ShouldThrowExactAsync<OverflowException>(() =>
            Serializer.DeserializeAsync<TimeSpan>(scalar).AsTask())).Message.ShouldBe(message);
        using var list = Input("<List><Item>" + literal + "</Item></List>");
        await using var items = Serializer.DeserializeAsyncEnumerable<TimeSpan>(list).GetAsyncEnumerator();
        await ShouldlyTestExtensions.ShouldThrowExactAsync<OverflowException>(() => items.MoveNextAsync().AsTask());
    }

    [Test]
    public async Task Nullable_duration_nil_is_distinct_from_zero_in_root_and_lists()
    {
        const string nil = " xmlns:xsi='http://www.w3.org/2001/XMLSchema-instance' xsi:nil='true'";
        string xml = "<TimeSpan" + nil + " />";
        Serializer.Deserialize<TimeSpan?>(xml).ShouldBeNull();
        using var scalar = Input(xml);
        (await Serializer.DeserializeAsync<TimeSpan?>(scalar)).ShouldBeNull();
        string listXml = "<List><Item" + nil + " /><Item>PT0S</Item><Item>-PT0.0000001S</Item></List>";
        TimeSpan?[] expected = { null, new TimeSpan(0), new TimeSpan(-1) };
        Serializer.Deserialize<List<TimeSpan?>>(listXml).ShouldBe(expected);
        using var list = Input(listXml);
        var actual = new List<TimeSpan?>();
        await foreach (var item in Serializer.DeserializeAsyncEnumerable<TimeSpan?>(list)) actual.Add(item);
        actual.ShouldBe(expected);
    }

    private static async Task CheckReads(string literal, long ticks)
    {
        string xml = "<TimeSpan>" + literal + "</TimeSpan>";
        var expected = new TimeSpan(ticks);
        Serializer.Deserialize<TimeSpan>(xml).Ticks.ShouldBe(ticks);
        Serializer.Deserialize(xml, typeof(TimeSpan)).ShouldBe(expected);
        Serializer.Deserialize<TimeSpan?>(xml).ShouldBe((TimeSpan?)expected);
        Serializer.Deserialize<TimeSpan>(Encoding.UTF8.GetBytes(xml)).Ticks.ShouldBe(ticks);
        using var sync = Input(xml);
        Serializer.Deserialize<TimeSpan>(sync).Ticks.ShouldBe(ticks);
        sync.CanRead.ShouldBeTrue();
        var members = Serializer.Deserialize<IndependentScalarMembers<TimeSpan>>(
            "<scalar a='" + literal + "'><value>" + literal + "</value></scalar>")!;
        members.Attribute.Ticks.ShouldBe(ticks);
        members.Element.Ticks.ShouldBe(ticks);
        Serializer.Deserialize<IndependentScalarText<TimeSpan>>(
            "<text>" + literal + "</text>")!.Value.Ticks.ShouldBe(ticks);
        string listXml = "<List><Item>" + literal + "</Item></List>";
        Serializer.Deserialize<List<TimeSpan>>(listXml).ShouldBe(new[] { expected });
        using var scalar = Input(xml);
        (await Serializer.DeserializeAsync<TimeSpan>(scalar)).Ticks.ShouldBe(ticks);
        scalar.CanRead.ShouldBeTrue();
        using var list = Input(listXml);
        await using var items = Serializer.DeserializeAsyncEnumerable<TimeSpan>(list).GetAsyncEnumerator();
        (await items.MoveNextAsync()).ShouldBeTrue();
        items.Current.Ticks.ShouldBe(ticks);
        (await items.MoveNextAsync()).ShouldBeFalse();
        list.CanRead.ShouldBeTrue();
    }

    private static MemoryStream Input(string xml) => new(Encoding.UTF8.GetBytes(xml));
}
