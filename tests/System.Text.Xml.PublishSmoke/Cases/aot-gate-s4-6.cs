using System.Text;
using System.Text.Xml.Dom;
using System.Text.Xml.Geospatial.Gml;
using System.Text.Xml.Geospatial.Gpx;
using System.Text.Xml.Geospatial.Kml;
using System.Text.Xml.Geospatial.Metadata;

namespace SystemTextXml.PublishSmoke;

internal static partial class AotGateProgram
{
    private static void VerifyS4_6Geospatial()
    {
        // 1. GPX 1.1 round-trip + extensions + bounds check
        const string gpxXml = "<gpx version=\"1.1\" creator=\"aot\" xmlns=\"http://www.topografix.com/GPX/1/1\" xmlns:ext=\"urn:ext\"><wpt lat=\"45.1\" lon=\"-121.7\"><ele>1800.5</ele><extensions><ext:tag>ok</ext:tag></extensions></wpt></gpx>";
        GpxDocument gpx = GpxReader.Read(gpxXml);
        byte[] gpxRt = GpxWriter.WriteToUtf8Bytes(gpx);
        GpxDocument gpx2 = GpxReader.Read(gpxRt);
        Require(gpx2.Waypoints.Count == 1 && gpx2.Waypoints[0].Extensions is not null, "GPX AOT round-trip mismatch");

        // 2. KML 2.2 + gx:Track + KMZ round-trip + deny-by-default SSRF guard
        const string kmlXml = "<kml xmlns=\"http://www.opengis.net/kml/2.2\" xmlns:gx=\"http://www.google.com/kml/ext/2.2\"><Placemark><gx:Track><when>2026-01-01T00:00:00Z</when><gx:coord>-121.7 45.1 1800</gx:coord></gx:Track></Placemark></kml>";
        KmlDocument kml = KmlReader.Read(kmlXml);
        using (var ms = new MemoryStream())
        {
            using (KmzPackageWriter kmzWriter = KmzPackageWriter.Create(ms, leaveOpen: true))
            {
                kmzWriter.WriteMainKml(kml);
                kmzWriter.Finish();
            }
            ms.Position = 0;
            using KmzPackageReader kmzReader = KmzPackageReader.Open(ms, leaveOpen: true);
            KmlDocument kmlRt = kmzReader.ReadMainKml();
            Require(kmlRt.Feature is KmlPlacemark { Geometry: KmlGxTrack { Coordinates.Count: 1 } }, "KMZ/KML AOT round-trip mismatch");
        }
        bool ssrfBlocked = false;
        try
        {
            _ = KmlReader.Read("<kml xmlns=\"http://www.opengis.net/kml/2.2\"><NetworkLink><Link><href>http://169.254.169.254/</href></Link></NetworkLink></kml>");
        }
        catch (KmlException ex) when (ex.FailureKind == KmlFailureKind.NetworkLinkDenied)
        {
            ssrfBlocked = true;
        }
        Require(ssrfBlocked, "KML NetworkLink SSRF was not denied by default in AOT");

        // 3. GML streaming posList + xlink diamond-DAG resolver
        const string gmlXml = "<gml:LineString xmlns:gml=\"http://www.opengis.net/gml/3.2\" srsName=\"EPSG:4326\" srsDimension=\"2\"><gml:posList count=\"2\">1.5 2.5 3.5 4.5</gml:posList></gml:LineString>";
        using (var gs = new MemoryStream(Encoding.UTF8.GetBytes(gmlXml)))
        using (var gmlReader = new GmlCoordinateStreamReader(gs))
        {
            Require(gmlReader.MoveNextPosList(), "GML posList not found in AOT");
            Span<double> coords = stackalloc double[8];
            int count = gmlReader.ReadDoubles(coords);
            Require(count == 4 && Math.Abs(coords[3] - 4.5) < 1e-9, "GML streamed coords mismatch in AOT");
        }
        const string gmlGraph = "<r xmlns:gml=\"http://www.opengis.net/gml/3.2\" xmlns:xlink=\"http://www.w3.org/1999/xlink\"><a gml:id=\"a\"><ref xlink:href=\"#b\"/></a><b gml:id=\"b\"/></r>";
        using (XmlDocument gdoc = XmlDocument.Parse(gmlGraph))
        {
            var gres = new GmlReferenceResolver(gdoc);
            GmlTraversalResult tr = gres.Traverse(gres.IdIndex.Resolve("#a"));
            Require(tr.ExpandedReferences == 1, "GML reference traversal mismatch in AOT");
        }

        // 4. ISO 19115-3 2023 + INSPIRE Schematron xpath2 (reusing parsed XmlDocument to avoid STX7015)
        const string isoXml = """
            <mdb:MD_Metadata xmlns:mdb="https://schemas.isotc211.org/19115/-3/mdb/1.0" xmlns:mri="https://schemas.isotc211.org/19115/-3/mri/1.0" xmlns:cit="https://schemas.isotc211.org/19115/-3/cit/2.0" xmlns:mcc="https://schemas.isotc211.org/19115/-3/mcc/1.0" xmlns:gco="https://schemas.isotc211.org/19115/-3/gco/1.0" xmlns:gex="https://schemas.isotc211.org/19115/-3/gex/1.0">
              <mdb:metadataIdentifier><mcc:MD_Identifier><mcc:code><gco:CharacterString>aot-iso-1</gco:CharacterString></mcc:code></mcc:MD_Identifier></mdb:metadataIdentifier>
              <mdb:contact><cit:CI_Responsibility><cit:party><cit:CI_Organisation><cit:name><gco:CharacterString>AOT Org</gco:CharacterString></cit:name></cit:CI_Organisation></cit:party></cit:CI_Responsibility></mdb:contact>
              <mdb:dateInfo><cit:CI_Date><cit:date><gco:Date>2026-05-01</gco:Date></cit:date></cit:CI_Date></mdb:dateInfo>
              <mdb:identificationInfo><mri:MD_DataIdentification><mri:citation><cit:CI_Citation><cit:title><gco:CharacterString>AOT Dataset</gco:CharacterString></cit:title></cit:CI_Citation></mri:citation><mri:abstract><gco:CharacterString>AOT metadata validation check.</gco:CharacterString></mri:abstract><mri:extent><gex:EX_Extent><gex:geographicElement><gex:EX_GeographicBoundingBox><gex:westBoundLongitude><gco:Decimal>-1</gco:Decimal></gex:westBoundLongitude><gex:eastBoundLongitude><gco:Decimal>1</gco:Decimal></gex:eastBoundLongitude><gex:southBoundLatitude><gco:Decimal>-1</gco:Decimal></gex:southBoundLatitude><gex:northBoundLatitude><gco:Decimal>1</gco:Decimal></gex:northBoundLatitude></gex:EX_GeographicBoundingBox></gex:geographicElement></gex:EX_Extent></mri:extent></mri:MD_DataIdentification></mdb:identificationInfo>
            </mdb:MD_Metadata>
            """;
        using (XmlDocument isoDoc = XmlDocument.Parse(isoXml))
        {
            Iso19115ValidationResult isoRes = Iso19115MetadataValidator.Validate(isoDoc);
            Require(isoRes.IsValid && isoRes.Profile == Iso19115Profile.Iso19115Part3Edition2023, "ISO 19115-3 AOT validation mismatch");
        }

        Console.WriteLine("  OK System.Text.Xml.Geospatial.{Gpx,Kml,Gml,Metadata}");
    }
}
