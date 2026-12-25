using CoreXml.Geospatial.Kml;
using Xunit;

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

    [Theory]
    [InlineData("<when/>")]
    [InlineData("<when>2026</when>")]
    [InlineData("<when>2026-05</when>")]
    [InlineData("<when>2024-02-29</when>")]
    [InlineData("<when>2026-05-01Z</when>")]
    [InlineData("<when>2026-05-01T12:30:45.5+02:00</when>")]
    [InlineData("<when>2026-05-01T24:00:00.000Z</when>")]
    public void KmlReader_GxTrack_AcceptsValidDateTimeFormsAndEmptyWhen(string whenXml)
    {
        KmlDocument doc = KmlReader.Read(BuildTrackKml(whenXml));
        Assert.Single(Assert.IsType<KmlContainer>(doc.Feature).Features);
    }

    [Theory]
    [InlineData("<when>0000</when>")]
    [InlineData("<when>2026-13</when>")]
    [InlineData("<when>2025-02-29</when>")]
    [InlineData("<when>2026-05-01T24:00:01Z</when>")]
    [InlineData("<when>2026-05-01T12:00:00z</when>")]
    [InlineData("<when>not-a-date</when>")]
    public void KmlReader_GxTrack_RejectsInvalidWhenValues(string whenXml)
    {
        KmlException ex = Assert.Throws<KmlException>(() => KmlReader.Read(BuildTrackKml(whenXml)));
        Assert.Equal(KmlFailureKind.InvalidStructure, ex.FailureKind);
    }
}
