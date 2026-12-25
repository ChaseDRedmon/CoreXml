using CoreXml.LegalDocML;
using Xunit;

namespace CoreXml.LegalDocML.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [Theory]
    [InlineData("/akn/us/act/0000/1")]
    [InlineData("/akn/us/act/2024/1/eng@0000")]
    [InlineData("/akn/us/act/2024/1/eng@2025-02-29")]
    public void FrbrUri_RejectsZeroYearAndInvalidVersionDates(string uri)
    {
        Assert.False(FrbrUri.TryParse(uri, out _));
    }

    [Fact]
    public void AkomaNtoso_EmitsInvalidDateForMissingOrMalformedEventRefAndPeriodDate()
    {
        const string xml = """
            <akomaNtoso xmlns="http://docs.oasis-open.org/legaldocml/ns/akn/3.0">
              <act name="a">
                <meta>
                  <lifecycle>
                    <eventRef eId="e1" date="2025-02-29"/>
                    <eventRef eId="e2"/>
                  </lifecycle>
                </meta>
                <body>
                  <article eId="art_1">
                    <content>
                      <p>Base <ins eId="i1" period="#2026-03-01">valid</ins><ins eId="i2" period="#2025-02-29">bad</ins></p>
                    </content>
                  </article>
                </body>
              </act>
            </akomaNtoso>
            """;

        AkomaNtosoDocument doc = AkomaNtosoDocument.Parse(xml);
        Assert.False(doc.IsValid);
        Assert.Contains(doc.Diagnostics, d => string.Equals(d.Code, "AKN-INVALID-DATE", StringComparison.Ordinal) && d.Location.Contains("e1", StringComparison.Ordinal));
        Assert.Contains(doc.Diagnostics, d => string.Equals(d.Code, "AKN-INVALID-DATE", StringComparison.Ordinal) && d.Location.Contains("e2", StringComparison.Ordinal));
        Assert.Contains(doc.Diagnostics, d => string.Equals(d.Code, "AKN-INVALID-DATE", StringComparison.Ordinal) && d.Location.Contains("i2", StringComparison.Ordinal));
        Assert.Equal(new DateOnly(2026, 3, 1), Assert.Single(doc.Amendments, a => string.Equals(a.Id, "i1", StringComparison.Ordinal)).EffectiveDate);
        Assert.Null(Assert.Single(doc.Amendments, a => string.Equals(a.Id, "i2", StringComparison.Ordinal)).EffectiveDate);
    }
}
