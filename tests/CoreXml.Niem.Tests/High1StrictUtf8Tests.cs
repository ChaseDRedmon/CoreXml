using CoreXml.Niem;
using Xunit;

namespace CoreXml.Niem.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void NiemConformanceTargetValidator_ValidateSchemaStringWithUnpairedSurrogate_ReturnsInvalidResult()
    {
        NiemValidationResult fromBytes = NiemConformanceTargetValidator.ValidateSchema([.. "<xs:schema>"u8, 0xFF, .. "</xs:schema>"u8]);
        Assert.False(fromBytes.IsValid);

        NiemValidationResult fromStr = NiemConformanceTargetValidator.ValidateSchema("<xs:schema>bad\uD800</xs:schema>");
        Assert.False(fromStr.IsValid);
        Assert.Contains(fromStr.Diagnostics, d => string.Equals(d.Code, "NIEM-XML-SYNTAX", StringComparison.Ordinal));
    }
}
