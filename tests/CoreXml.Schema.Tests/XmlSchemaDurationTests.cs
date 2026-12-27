using System.Text;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Schema.Tests;

public sealed class XmlSchemaDurationTests
{
    [Test]
    public void TryParse_AndPartialOrder_MatchXsdSpec()
    {
        XmlSchemaDuration.TryParse("P1Y", out XmlSchemaDuration oneYear).ShouldBeTrue();
        XmlSchemaDuration.TryParse(Encoding.UTF8.GetBytes("P12M"), out XmlSchemaDuration twelveMonths).ShouldBeTrue();
        XmlSchemaDuration.TryParse("P365D", out XmlSchemaDuration d365).ShouldBeTrue();
        XmlSchemaDuration.TryParse("P1M", out XmlSchemaDuration oneMonth).ShouldBeTrue();
        XmlSchemaDuration.TryParse("P30D", out XmlSchemaDuration d30).ShouldBeTrue();
        XmlSchemaDuration.TryParse("P400Y", out XmlSchemaDuration y400).ShouldBeTrue();
        XmlSchemaDuration.TryParse("P146097D", out XmlSchemaDuration d146097).ShouldBeTrue();

        twelveMonths.ShouldBe(oneYear);
        twelveMonths.GetHashCode().ShouldBe(oneYear.GetHashCode());
        oneYear.ComparePartialTo(twelveMonths).ShouldBe(0);

        d146097.ShouldBe(y400);
        d146097.GetHashCode().ShouldBe(y400.GetHashCode());

        // P1M vs P30D is indeterminate per XML Schema Part 2 §3.2.6.2.
        oneMonth.ComparePartialTo(d30).ShouldBeNull();
        d30.ShouldNotBe(oneMonth);
        // P1Y vs P365D is indeterminate (365 in non-leap year, 366 in leap year).
        oneYear.ComparePartialTo(d365).ShouldBeNull();
    }
    [TestCase("")]
    [TestCase("P")]
    [TestCase("PT")]
    [TestCase("P1DT")]
    [TestCase("P1.5D")]
    [TestCase("P1M1Y")]
    [TestCase("PT1.S")]
    [TestCase("1Y")]
    public void TryParse_RejectsMalformedDurations(string input)
    {
        XmlSchemaDuration.TryParse(input.AsSpan(), out _).ShouldBeFalse();
        XmlSchemaDuration.TryParse(Encoding.UTF8.GetBytes(input), out _).ShouldBeFalse();
    }

    [Test]
    public void TryParse_PreservesSubTickPrecisionInComparisons()
    {
        XmlSchemaDuration.TryParse("PT1.00000001S", out XmlSchemaDuration a).ShouldBeTrue();
        XmlSchemaDuration.TryParse("PT1.00000002S", out XmlSchemaDuration b).ShouldBeTrue();
        XmlSchemaDuration.TryParse("-PT1.00000001S", out XmlSchemaDuration na).ShouldBeTrue();
        XmlSchemaDuration.TryParse("-PT1.00000002S", out XmlSchemaDuration nb).ShouldBeTrue();

        a.ComparePartialTo(b).ShouldBe(-1);
        na.ComparePartialTo(nb).ShouldBe(1);
        b.ShouldNotBe(a);
    }
}
