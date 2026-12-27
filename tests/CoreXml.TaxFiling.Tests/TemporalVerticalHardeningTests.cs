using CoreXml.TaxFiling;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.TaxFiling.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [TestCase("0000")]
    [TestCase("0999")]
    [TestCase("202")]
    public void IrsMef_RejectsZeroOrLeadingZeroTaxYr(string taxYr)
    {
        string xml = $"""
            <IRSSubmissionManifest xmlns="http://www.irs.gov/efile">
              <SubmissionId>12345620250010000001</SubmissionId>
              <EFIN>123456</EFIN>
              <TaxYr>{taxYr}</TaxYr>
            </IRSSubmissionManifest>
            """;

        TaxFilingValidationResult res = IrsMefValidator.ValidateManifest(xml);
        res.IsValid.ShouldBeFalse();
        res.Diagnostics.Any(d => string.Equals(d.Code, "MEF-TAX-YR", StringComparison.Ordinal)).ShouldBeTrue();
    }

    [Test]
    public void IrsMef_AcceptsValidFourDigitTaxYr()
    {
        const string xml = """
            <IRSSubmissionManifest xmlns="http://www.irs.gov/efile">
              <SubmissionId>12345620250010000001</SubmissionId>
              <EFIN>123456</EFIN>
              <TaxYr>2025</TaxYr>
            </IRSSubmissionManifest>
            """;

        TaxFilingValidationResult res = IrsMefValidator.ValidateManifest(xml);
        res.Diagnostics.Any(d => string.Equals(d.Code, "MEF-TAX-YR", StringComparison.Ordinal)).ShouldBeFalse();
    }
}
