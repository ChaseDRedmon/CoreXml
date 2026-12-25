using CoreXml.TaxFiling;
using Xunit;

namespace CoreXml.TaxFiling.Tests;

public sealed class TemporalVerticalHardeningTests
{
    [Theory]
    [InlineData("0000")]
    [InlineData("0999")]
    [InlineData("202")]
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
        Assert.False(res.IsValid);
        Assert.Contains(res.Diagnostics, d => string.Equals(d.Code, "MEF-TAX-YR", StringComparison.Ordinal));
    }

    [Fact]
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
        Assert.DoesNotContain(res.Diagnostics, d => string.Equals(d.Code, "MEF-TAX-YR", StringComparison.Ordinal));
    }
}
