using CoreXml.Geospatial.Metadata;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Geospatial.Metadata.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void Iso19115MetadataValidator_ValidateStringWithUnpairedSurrogate_ThrowsIso19115InvalidXml()
    {
        Iso19115Exception ex = ShouldlyTestExtensions.ShouldThrowExact<Iso19115Exception>(() => Iso19115MetadataValidator.Validate("<MD_Metadata>bad\uD800</MD_Metadata>"));
        ex.FailureKind.ShouldBe(Iso19115FailureKind.InvalidXml);
    }
}
