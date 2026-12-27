using CoreXml.Geospatial.Gpx;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Geospatial.Gpx.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void GpxReader_ReadStringWithUnpairedSurrogate_ThrowsGpxInvalidXml()
    {
        GpxException ex = ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => GpxReader.Read("<gpx version=\"1.1\" creator=\"t\">bad\uD800</gpx>"));
        ex.FailureKind.ShouldBe(GpxFailureKind.InvalidXml);
    }
}
