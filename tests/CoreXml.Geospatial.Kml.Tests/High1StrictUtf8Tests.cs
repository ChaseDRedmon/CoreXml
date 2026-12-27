using CoreXml.Geospatial.Kml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Geospatial.Kml.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void KmlReader_ReadStringWithUnpairedSurrogate_ThrowsKmlInvalidXml()
    {
        KmlException ex = ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => KmlReader.Read("<kml>bad\uD800</kml>"));
        ex.FailureKind.ShouldBe(KmlFailureKind.InvalidXml);
    }
}
