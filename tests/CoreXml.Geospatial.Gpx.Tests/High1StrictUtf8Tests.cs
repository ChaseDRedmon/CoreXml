using CoreXml.Geospatial.Gpx;
using Xunit;

namespace CoreXml.Geospatial.Gpx.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void GpxReader_ReadStringWithUnpairedSurrogate_ThrowsGpxInvalidXml()
    {
        GpxException ex = Assert.Throws<GpxException>(() => GpxReader.Read("<gpx version=\"1.1\" creator=\"t\">bad\uD800</gpx>"));
        Assert.Equal(GpxFailureKind.InvalidXml, ex.FailureKind);
    }
}
