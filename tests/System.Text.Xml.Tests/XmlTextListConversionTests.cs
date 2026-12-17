using System.Collections;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlTextListConversionTests
{
    [Fact]
    public void SingleSpacesAndGeneralXmlWhitespacePreserveTypesAndOwnership()
    {
        foreach (int count in new[] { 0, 1, 2, 7, 16, 31, 65, 128, 257 })
        foreach (string gap in new[] { " ", "  ", "\r", "\n", "\t", " \t\r\n " })
        {
            string joined = string.Join(gap, Enumerable.Repeat("x\u00A0😀\u2028", count));
            foreach (string text in new[] { joined, " " + joined, joined + gap, joined + gap + "end" })
            {
                var expected = text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                var strings = Assert.IsType<string[]>(ReaderContentConversion.ChangeType(text, typeof(string[,])));
                var objects = Assert.IsType<object[]>(ReaderContentConversion.ChangeType(text, typeof(object[,])));
                Assert.Equal(expected, strings, StringComparer.Ordinal);
                Assert.Equal(expected, objects.Cast<string>(), StringComparer.Ordinal);
                Assert.NotSame(strings, ReaderContentConversion.ChangeType(text, typeof(string[])));
                Assert.NotSame(objects, ReaderContentConversion.ChangeType(text, typeof(object[])));
                if (objects.Length > 0) objects[0] = 42;
                foreach (var type in new[] { typeof(IEnumerable), typeof(ICollection), typeof(IList) })
                {
                    var list = Assert.IsType<List<string>>(ReaderContentConversion.ChangeType(text, type));
                    Assert.Equal(expected, list, StringComparer.Ordinal);
                    list.Add("another");
                    Assert.Equal(expected, strings, StringComparer.Ordinal);
                }
            }
        }
    }

    [Fact]
    public void AWholeStringIsReturnedAsTheOnlyToken()
    {
        string original = new string('Z', 257);
        var objects = Assert.IsType<object[]>(ReaderContentConversion.ChangeType(original, typeof(object[])));
        var strings = Assert.IsType<string[]>(ReaderContentConversion.ChangeType(original, typeof(string[])));
        var list = Assert.IsType<List<string>>(ReaderContentConversion.ChangeType(original, typeof(IList)));
        Assert.Same(original, Assert.Single(objects));
        Assert.Same(original, Assert.Single(strings));
        Assert.Same(original, Assert.Single(list));
    }

    [Fact]
    public void DurationsKeepTheRangeAndFractionOfEachToken()
    {
        const string text = " -P10675199DT2H48M5.4775808S\tP10675199DT2H48M5.4775807S\r\n" +
            "P0D   P1DT2H   PT0.123456789S  -PT0.0000001S ";
        var times = Assert.IsType<TimeSpan[]>(ReaderContentConversion.ChangeType(text, typeof(TimeSpan[,])));
        Assert.Equal(new[] { long.MinValue, long.MaxValue, 0, 26 * TimeSpan.TicksPerHour, 1234567, -1 },
            times.Select(item => item.Ticks));

        var many = string.Join(' ', Enumerable.Repeat("P1Y2M", 128));
        var values = Assert.IsType<TimeSpan[]>(ReaderContentConversion.ChangeType(many, typeof(TimeSpan[])));
        Assert.Equal(128, values.Length);
        Assert.All(values, item => Assert.Equal(TimeSpan.FromDays(425), item));
    }

    [Fact]
    public void AFailedDurationNamesOnlyTheOffendingToken()
    {
        foreach (string token in new[] { "P", "P1.5D", "PT1SX", "P2147483648D", "P10675199DT2H48M5.4775808S" })
        {
            var single = Xunit.Record.Exception(() => ReaderContentConversion.ChangeType(token, typeof(TimeSpan)));
            Assert.NotNull(single);
            var list = Xunit.Record.Exception(() => ReaderContentConversion.ChangeType("PT2S\t" + token + "  P", typeof(TimeSpan[])));
            Assert.NotNull(list);
            Assert.Equal((single.GetType(), single.Message), (list.GetType(), list.Message));
        }
        var serializer = Assert.Throws<FormatException>(() => ScalarDuration.Parse("  bad  "));
        Assert.Equal("The string '  bad  ' is not a valid TimeSpan value.", serializer.Message);
        var reader = Assert.Throws<FormatException>(() => ScalarDuration.ParseReaderDuration("  bad  "));
        Assert.Equal("The string 'bad' is not a valid Duration value.", reader.Message);
    }

    [Fact]
    public void ReaderLeavesTheCursorAtTheFollowingElement()
    {
        using var input = new StringReader("<r><a>word&#x20;two</a><b>PT1S&#x9;PT2S</b><c/></r>");
        using var reader = new XmlSerializerOptions().CreateReader(input);
        Assert.True(reader.Read());
        Assert.True(reader.Read());
        var words = Assert.IsType<object[]>(reader.ReadElementContentAs(typeof(object[]), null!));
        Assert.Equal(new[] { "word", "two" }, words.Cast<string>(), StringComparer.Ordinal);
        Assert.Equal("b", reader.Name);
        var times = Assert.IsType<TimeSpan[]>(reader.ReadElementContentAs(typeof(TimeSpan[]), null!));
        Assert.Equal(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) }, times);
        Assert.Equal("c", reader.Name);
    }
}
