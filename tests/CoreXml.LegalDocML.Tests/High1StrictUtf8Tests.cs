using CoreXml.LegalDocML;
using Xunit;

namespace CoreXml.LegalDocML.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void LegalDocML_UnpairedSurrogates_MatchByteSpanContracts()
    {
        AkomaNtosoDocument fromBytes = AkomaNtosoDocument.Parse([.. "<akomaNtoso>"u8, 0xFF, .. "</akomaNtoso>"u8]);
        Assert.False(fromBytes.IsValid);

        AkomaNtosoDocument fromStr = AkomaNtosoDocument.Parse("<akomaNtoso>bad\uD800</akomaNtoso>");
        Assert.False(fromStr.IsValid);
        Assert.Contains(fromStr.Diagnostics, d => string.Equals(d.Code, "AKN-SYNTAX", StringComparison.Ordinal));

        Assert.Throws<FormatException>(() => AkomaNtosoRedliner.ApplyAmendmentsToString("<akomaNtoso>bad\uDC00</akomaNtoso>", []));
    }
}
