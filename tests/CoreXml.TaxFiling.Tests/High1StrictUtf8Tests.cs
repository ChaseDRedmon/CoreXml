using CoreXml.TaxFiling;
using Xunit;

namespace CoreXml.TaxFiling.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void TaxFilingStringValidators_WithUnpairedSurrogate_ReturnInvalidSyntaxResult()
    {
        string badXml = "<CRS_OECD>bad\uD800</CRS_OECD>";

        TaxFilingValidationResult crs = CrsV3Validator.Validate(badXml);
        Assert.False(crs.IsValid);
        Assert.Contains(crs.Diagnostics, d => string.Equals(d.Code, "XML-SYNTAX", StringComparison.Ordinal));

        Assert.False(Fatca201Validator.Validate(badXml).IsValid);
        Assert.False(CbcV2Validator.Validate(badXml).IsValid);
        Assert.False(Saft20Validator.Validate(badXml).IsValid);
        Assert.False(IrsMefValidator.ValidateManifest(badXml).IsValid);

        TaxFilingValidationResult overLimit = CrsV3Validator.Validate(
            "<CRS_OECD/>",
            new TaxFilingValidationOptions { MaxDocumentBytes = 5 });
        Assert.False(overLimit.IsValid);
        Assert.Contains(overLimit.Diagnostics, d => string.Equals(d.Code, "TAX-SIZE-LIMIT", StringComparison.Ordinal));
    }
}
