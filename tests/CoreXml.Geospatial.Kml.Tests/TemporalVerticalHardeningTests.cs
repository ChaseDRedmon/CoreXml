using CoreXml.Geospatial.Kml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Geospatial.Kml.Tests;

public sealed class TemporalVerticalHardeningTests
{
    private static string BuildTrackKml(string whenXml) =>
        $"""
        <kml xmlns="http://www.opengis.net/kml/2.2" xmlns:gx="http://www.google.com/kml/ext/2.2">
          <Document>
            <Placemark>
              <gx:Track>
                {whenXml}
                <gx:coord>-122.0 37.0 0</gx:coord>
              </gx:Track>
            </Placemark>
          </Document>
        </kml>
        """;
    [TestCase("<when/>")]
    [TestCase("<when>2026</when>")]
    [TestCase("<when>2026-05</when>")]
    [TestCase("<when>2024-02-29</when>")]
    [TestCase("<when>2026-05-01Z</when>")]
    [TestCase("<when>2026-05-01T12:30:45.5+02:00</when>")]
    [TestCase("<when>2026-05-01T24:00:00.000Z</when>")]
    public void KmlReader_GxTrack_AcceptsValidDateTimeFormsAndEmptyWhen(string whenXml)
    {
        KmlDocument doc = KmlReader.Read(BuildTrackKml(whenXml));
        doc.Feature.ShouldBeOfType<KmlContainer>().Features.ShouldHaveSingleItem();
    }
    [TestCase("<when>0000</when>")]
    [TestCase("<when>2026-13</when>")]
    [TestCase("<when>2025-02-29</when>")]
    [TestCase("<when>2026-05-01T24:00:01Z</when>")]
    [TestCase("<when>2026-05-01T12:00:00z</when>")]
    [TestCase("<when>not-a-date</when>")]
    public void KmlReader_GxTrack_RejectsInvalidWhenValues(string whenXml)
    {
        KmlException ex = ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => KmlReader.Read(BuildTrackKml(whenXml)));
        ex.FailureKind.ShouldBe(KmlFailureKind.InvalidStructure);
    }
}
