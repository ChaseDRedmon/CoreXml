using CoreXml.LegalDocML;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.LegalDocML.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void LegalDocML_UnpairedSurrogates_MatchByteSpanContracts()
    {
        AkomaNtosoDocument fromBytes = AkomaNtosoDocument.Parse([.. "<akomaNtoso>"u8, 0xFF, .. "</akomaNtoso>"u8]);
        fromBytes.IsValid.ShouldBeFalse();

        AkomaNtosoDocument fromStr = AkomaNtosoDocument.Parse("<akomaNtoso>bad\uD800</akomaNtoso>");
        fromStr.IsValid.ShouldBeFalse();
        fromStr.Diagnostics.Any(d => string.Equals(d.Code, "AKN-SYNTAX", StringComparison.Ordinal)).ShouldBeTrue();

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => AkomaNtosoRedliner.ApplyAmendmentsToString("<akomaNtoso>bad\uDC00</akomaNtoso>", []));
    }
}
