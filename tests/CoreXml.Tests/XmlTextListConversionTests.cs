using System.Collections;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlTextListConversionTests
{
    [Test]
    public void SingleSpacesAndGeneralXmlWhitespacePreserveTypesAndOwnership()
    {
        foreach (int count in new[] { 0, 1, 2, 7, 16, 31, 65, 128, 257 })
        foreach (string gap in new[] { " ", "  ", "\r", "\n", "\t", " \t\r\n " })
        {
            string joined = string.Join(gap, Enumerable.Repeat("x\u00A0😀\u2028", count));
            foreach (string text in new[] { joined, " " + joined, joined + gap, joined + gap + "end" })
            {
                var expected = text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
                var strings = ReaderContentConversion.ChangeType(text, typeof(string[,])).ShouldBeOfType<string[]>();
                var objects = ReaderContentConversion.ChangeType(text, typeof(object[,])).ShouldBeOfType<object[]>();
                NUnit.Framework.Assert.That(strings, Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                NUnit.Framework.Assert.That(objects.Cast<string>(), Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                ReaderContentConversion.ChangeType(text, typeof(string[])).ShouldNotBeSameAs(strings);
                ReaderContentConversion.ChangeType(text, typeof(object[])).ShouldNotBeSameAs(objects);
                if (objects.Length > 0) objects[0] = 42;
                foreach (var type in new[] { typeof(IEnumerable), typeof(ICollection), typeof(IList) })
                {
                    var list = ReaderContentConversion.ChangeType(text, type).ShouldBeOfType<List<string>>();
                    NUnit.Framework.Assert.That(list, Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                    list.Add("another");
                    NUnit.Framework.Assert.That(strings, Is.EqualTo(expected).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
                }
            }
        }
    }

    [Test]
    public void AWholeStringIsReturnedAsTheOnlyToken()
    {
        string original = new string('Z', 257);
        var objects = ReaderContentConversion.ChangeType(original, typeof(object[])).ShouldBeOfType<object[]>();
        var strings = ReaderContentConversion.ChangeType(original, typeof(string[])).ShouldBeOfType<string[]>();
        var list = ReaderContentConversion.ChangeType(original, typeof(IList)).ShouldBeOfType<List<string>>();
        objects.ShouldHaveSingleItem().ShouldBeSameAs(original);
        strings.ShouldHaveSingleItem().ShouldBeSameAs(original);
        list.ShouldHaveSingleItem().ShouldBeSameAs(original);
    }

    [Test]
    public void DurationsKeepTheRangeAndFractionOfEachToken()
    {
        const string text = " -P10675199DT2H48M5.4775808S\tP10675199DT2H48M5.4775807S\r\n" +
            "P0D   P1DT2H   PT0.123456789S  -PT0.0000001S ";
        var times = ReaderContentConversion.ChangeType(text, typeof(TimeSpan[,])).ShouldBeOfType<TimeSpan[]>();
        times.Select(item => item.Ticks).ShouldBe(new[] { long.MinValue, long.MaxValue, 0, 26 * TimeSpan.TicksPerHour, 1234567, -1 });

        var many = string.Join(' ', Enumerable.Repeat("P1Y2M", 128));
        var values = ReaderContentConversion.ChangeType(many, typeof(TimeSpan[])).ShouldBeOfType<TimeSpan[]>();
        values.Length.ShouldBe(128);
        values.ShouldAllMatch(item => item.ShouldBe(TimeSpan.FromDays(425)));
    }

    [Test]
    public void AFailedDurationNamesOnlyTheOffendingToken()
    {
        foreach (string token in new[] { "P", "P1.5D", "PT1SX", "P2147483648D", "P10675199DT2H48M5.4775808S" })
        {
            var single = TestRecord.Exception(() => ReaderContentConversion.ChangeType(token, typeof(TimeSpan)));
            single.ShouldNotBeNull();
            var list = TestRecord.Exception(() => ReaderContentConversion.ChangeType("PT2S\t" + token + "  P", typeof(TimeSpan[])));
            list.ShouldNotBeNull();
            ((list.GetType(), list.Message)).ShouldBe((single.GetType(), single.Message));
        }
        var serializer = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ScalarDuration.Parse("  bad  "));
        serializer.Message.ShouldBe("The XML value is not a valid TimeSpan.");
        var reader = ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => ScalarDuration.ParseReaderDuration("  bad  "));
        reader.Message.ShouldBe("The XML value is not a valid Duration.");
    }

    [Test]
    public void ReaderLeavesTheCursorAtTheFollowingElement()
    {
        using var input = new StringReader("<r><a>word&#x20;two</a><b>PT1S&#x9;PT2S</b><c/></r>");
        using var reader = new XmlSerializerOptions().CreateReader(input);
        reader.Read().ShouldBeTrue();
        reader.Read().ShouldBeTrue();
        var words = reader.ReadElementContentAs(typeof(object[]), null!).ShouldBeOfType<object[]>();
        NUnit.Framework.Assert.That(words.Cast<string>(), Is.EqualTo(new[] { "word", "two" }).Using((System.Collections.Generic.IEqualityComparer<string>)StringComparer.Ordinal));
        reader.Name.ShouldBe("b");
        var times = reader.ReadElementContentAs(typeof(TimeSpan[]), null!).ShouldBeOfType<TimeSpan[]>();
        times.ShouldBe(new[] { TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(2) });
        reader.Name.ShouldBe("c");
    }
}
