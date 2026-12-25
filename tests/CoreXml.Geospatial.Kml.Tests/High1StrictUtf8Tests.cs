using CoreXml.Geospatial.Kml;
using Xunit;

namespace CoreXml.Geospatial.Kml.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void KmlReader_ReadStringWithUnpairedSurrogate_ThrowsKmlInvalidXml()
    {
        KmlException ex = Assert.Throws<KmlException>(() => KmlReader.Read("<kml>bad\uD800</kml>"));
        Assert.Equal(KmlFailureKind.InvalidXml, ex.FailureKind);
    }
}
