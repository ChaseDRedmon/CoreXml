using CoreXml.EInvoicing;
using Xunit;

namespace CoreXml.EInvoicing.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void EInvoicingStringValidators_WithUnpairedSurrogate_ReturnInvalidResultMatchingByteSpan()
    {
        string badXml = "<Invoice>bad\uD800</Invoice>";
        byte[] badBytes = [.. "<Invoice>"u8, 0xFF, .. "</Invoice>"u8];

        EInvoicingValidationResult fromBytes = En16931Validator.Validate(badBytes);
        Assert.False(fromBytes.IsValid);

        Assert.False(En16931Validator.Validate(badXml).IsValid);
        Assert.False(PeppolBis3Profile.Validate(badXml).IsValid);
        Assert.False(XRechnungProfile.Validate(badXml).IsValid);
        Assert.False(FacturXXmlProfile.Validate(badXml).IsValid);
        Assert.False(FatturaPa122Validator.Validate(badXml).IsValid);
    }
}
