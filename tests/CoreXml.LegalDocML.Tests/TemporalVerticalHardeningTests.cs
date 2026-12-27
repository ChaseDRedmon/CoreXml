using CoreXml.LegalDocML;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.LegalDocML.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [TestCase("/akn/us/act/0000/1")]
    [TestCase("/akn/us/act/2024/1/eng@0000")]
    [TestCase("/akn/us/act/2024/1/eng@2025-02-29")]
    public void FrbrUri_RejectsZeroYearAndInvalidVersionDates(string uri)
    {
        FrbrUri.TryParse(uri, out _).ShouldBeFalse();
    }

    [Test]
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
        doc.IsValid.ShouldBeFalse();
        doc.Diagnostics.Any(d => string.Equals(d.Code, "AKN-INVALID-DATE", StringComparison.Ordinal) && d.Location.Contains("e1", StringComparison.Ordinal)).ShouldBeTrue();
        doc.Diagnostics.Any(d => string.Equals(d.Code, "AKN-INVALID-DATE", StringComparison.Ordinal) && d.Location.Contains("e2", StringComparison.Ordinal)).ShouldBeTrue();
        doc.Diagnostics.Any(d => string.Equals(d.Code, "AKN-INVALID-DATE", StringComparison.Ordinal) && d.Location.Contains("i2", StringComparison.Ordinal)).ShouldBeTrue();
        doc.Amendments.Where(a => string.Equals(a.Id, "i1", StringComparison.Ordinal)).ShouldHaveSingleItem().EffectiveDate.ShouldBe(new DateOnly(2026, 3, 1));
        doc.Amendments.Where(a => string.Equals(a.Id, "i2", StringComparison.Ordinal)).ShouldHaveSingleItem().EffectiveDate.ShouldBeNull();
    }
}
