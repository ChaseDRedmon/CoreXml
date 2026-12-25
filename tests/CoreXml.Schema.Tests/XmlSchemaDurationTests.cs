using System.Text;
using Xunit;

namespace CoreXml.Schema.Tests;

public sealed class XmlSchemaDurationTests
{
    [Fact]
    public void TryParse_AndPartialOrder_MatchXsdSpec()
    {
        Assert.True(XmlSchemaDuration.TryParse("P1Y", out XmlSchemaDuration oneYear));
        Assert.True(XmlSchemaDuration.TryParse(Encoding.UTF8.GetBytes("P12M"), out XmlSchemaDuration twelveMonths));
        Assert.True(XmlSchemaDuration.TryParse("P365D", out XmlSchemaDuration d365));
        Assert.True(XmlSchemaDuration.TryParse("P1M", out XmlSchemaDuration oneMonth));
        Assert.True(XmlSchemaDuration.TryParse("P30D", out XmlSchemaDuration d30));
        Assert.True(XmlSchemaDuration.TryParse("P400Y", out XmlSchemaDuration y400));
        Assert.True(XmlSchemaDuration.TryParse("P146097D", out XmlSchemaDuration d146097));

        Assert.Equal(oneYear, twelveMonths);
        Assert.Equal(oneYear.GetHashCode(), twelveMonths.GetHashCode());
        Assert.Equal(0, oneYear.ComparePartialTo(twelveMonths));

        Assert.Equal(y400, d146097);
        Assert.Equal(y400.GetHashCode(), d146097.GetHashCode());

        // P1M vs P30D is indeterminate per XML Schema Part 2 §3.2.6.2.
        Assert.Null(oneMonth.ComparePartialTo(d30));
        Assert.NotEqual(oneMonth, d30);
        // P1Y vs P365D is indeterminate (365 in non-leap year, 366 in leap year).
        Assert.Null(oneYear.ComparePartialTo(d365));
    }

    [Theory]
    [InlineData("")]
    [InlineData("P")]
    [InlineData("PT")]
    [InlineData("P1DT")]
    [InlineData("P1.5D")]
    [InlineData("P1M1Y")]
    [InlineData("PT1.S")]
    [InlineData("1Y")]
    public void TryParse_RejectsMalformedDurations(string input)
    {
        Assert.False(XmlSchemaDuration.TryParse(input.AsSpan(), out _));
        Assert.False(XmlSchemaDuration.TryParse(Encoding.UTF8.GetBytes(input), out _));
    }

    [Fact]
    public void TryParse_PreservesSubTickPrecisionInComparisons()
    {
        Assert.True(XmlSchemaDuration.TryParse("PT1.00000001S", out XmlSchemaDuration a));
        Assert.True(XmlSchemaDuration.TryParse("PT1.00000002S", out XmlSchemaDuration b));
        Assert.True(XmlSchemaDuration.TryParse("-PT1.00000001S", out XmlSchemaDuration na));
        Assert.True(XmlSchemaDuration.TryParse("-PT1.00000002S", out XmlSchemaDuration nb));

        Assert.Equal(-1, a.ComparePartialTo(b));
        Assert.Equal(1, na.ComparePartialTo(nb));
        Assert.NotEqual(a, b);
    }
}
