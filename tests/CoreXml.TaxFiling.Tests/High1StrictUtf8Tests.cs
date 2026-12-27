using CoreXml.TaxFiling;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.TaxFiling.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void TaxFilingStringValidators_WithUnpairedSurrogate_ReturnInvalidSyntaxResult()
    {
        string badXml = "<CRS_OECD>bad\uD800</CRS_OECD>";

        TaxFilingValidationResult crs = CrsV3Validator.Validate(badXml);
        crs.IsValid.ShouldBeFalse();
        crs.Diagnostics.Any(d => string.Equals(d.Code, "XML-SYNTAX", StringComparison.Ordinal)).ShouldBeTrue();

        Fatca201Validator.Validate(badXml).IsValid.ShouldBeFalse();
        CbcV2Validator.Validate(badXml).IsValid.ShouldBeFalse();
        Saft20Validator.Validate(badXml).IsValid.ShouldBeFalse();
        IrsMefValidator.ValidateManifest(badXml).IsValid.ShouldBeFalse();

        TaxFilingValidationResult overLimit = CrsV3Validator.Validate(
            "<CRS_OECD/>",
            new TaxFilingValidationOptions { MaxDocumentBytes = 5 });
        overLimit.IsValid.ShouldBeFalse();
        overLimit.Diagnostics.Any(d => string.Equals(d.Code, "TAX-SIZE-LIMIT", StringComparison.Ordinal)).ShouldBeTrue();
    }
}
