using CoreXml.Geospatial.Metadata;
using Xunit;

namespace CoreXml.Geospatial.Metadata.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void Iso19115MetadataValidator_ValidateStringWithUnpairedSurrogate_ThrowsIso19115InvalidXml()
    {
        Iso19115Exception ex = Assert.Throws<Iso19115Exception>(() => Iso19115MetadataValidator.Validate("<MD_Metadata>bad\uD800</MD_Metadata>"));
        Assert.Equal(Iso19115FailureKind.InvalidXml, ex.FailureKind);
    }
}
