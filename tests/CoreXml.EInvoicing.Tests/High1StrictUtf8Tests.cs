using CoreXml.EInvoicing;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.EInvoicing.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void EInvoicingStringValidators_WithUnpairedSurrogate_ReturnInvalidResultMatchingByteSpan()
    {
        string badXml = "<Invoice>bad\uD800</Invoice>";
        byte[] badBytes = [.. "<Invoice>"u8, 0xFF, .. "</Invoice>"u8];

        EInvoicingValidationResult fromBytes = En16931Validator.Validate(badBytes);
        fromBytes.IsValid.ShouldBeFalse();

        En16931Validator.Validate(badXml).IsValid.ShouldBeFalse();
        PeppolBis3Profile.Validate(badXml).IsValid.ShouldBeFalse();
        XRechnungProfile.Validate(badXml).IsValid.ShouldBeFalse();
        FacturXXmlProfile.Validate(badXml).IsValid.ShouldBeFalse();
        FatturaPa122Validator.Validate(badXml).IsValid.ShouldBeFalse();
    }
}
