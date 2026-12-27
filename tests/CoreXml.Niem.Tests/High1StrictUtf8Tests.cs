using CoreXml.Niem;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Niem.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void NiemConformanceTargetValidator_ValidateSchemaStringWithUnpairedSurrogate_ReturnsInvalidResult()
    {
        NiemValidationResult fromBytes = NiemConformanceTargetValidator.ValidateSchema([.. "<xs:schema>"u8, 0xFF, .. "</xs:schema>"u8]);
        fromBytes.IsValid.ShouldBeFalse();

        NiemValidationResult fromStr = NiemConformanceTargetValidator.ValidateSchema("<xs:schema>bad\uD800</xs:schema>");
        fromStr.IsValid.ShouldBeFalse();
        fromStr.Diagnostics.Any(d => string.Equals(d.Code, "NIEM-XML-SYNTAX", StringComparison.Ordinal)).ShouldBeTrue();
    }
}
