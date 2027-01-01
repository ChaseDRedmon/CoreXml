using System.IO.Compression;
using System.Text;
using CoreXml.Packaging.Zip;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Geospatial.Kml.Tests;

[TestFixture]
public sealed class KmlFailurePathTests
{
    [Test]
    public void KmlWriter_InvalidCoordinate_AbortsStreamBufferWithoutEmittingPartialXml()
    {
        var doc = new KmlDocument
        {
            Feature = new KmlPlacemark
            {
                Name = "InvalidPt",
                Geometry = new KmlPoint { Coordinate = new KmlCoordinate(Longitude: 500, Latitude: 0) },
            },
        };

        using var ms = new MemoryStream();
        ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() =>
            KmlWriter.Write(ms, doc, leaveOpen: true));

        ms.Length.ShouldBe(0);
    }

    [Test]
    public void KmzPackageWriter_FaultDuringWriteMainKml_DoesNotCommitTruncatedValidZip()
    {
        var badDoc = new KmlDocument
        {
            Feature = new KmlPlacemark
            {
                Name = "BadKmz",
                Geometry = new KmlPoint { Coordinate = new KmlCoordinate(Longitude: 500, Latitude: 0) },
            },
        };

        using var ms = new MemoryStream();
        using (KmzPackageWriter kmz = KmzPackageWriter.Create(ms, leaveOpen: true))
        {
            ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() =>
                kmz.WriteMainKml(badDoc));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
                kmz.Finish());
        }

        // Because WriteMainKml staged before opening the ZIP entry and Dispose did not write CD/EOCD,
        // opening the output as a KMZ/ZIP archive must fail closed.
        ms.Position = 0;
        ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() =>
            KmzPackageReader.Open(ms, leaveOpen: true));
    }

    [Test]
    public void KmlReader_UndeclaredPrefix_WrapsInKmlException()
    {
        byte[] xml = "<unk:kml/>"u8.ToArray();
        KmlException ex = ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() =>
            KmlReader.Read(xml));
        ex.FailureKind.ShouldBe(KmlFailureKind.InvalidXml);
        ex.InnerException.ShouldBeNull();
    }

    [Test]
    public void KmlWriter_InvalidNetworkLinkRefreshInterval_AbortsWithZeroBytesAndBlocksReuse()
    {
        var badDoc = new KmlDocument
        {
            Feature = new KmlNetworkLink
            {
                Name = "NL",
                Href = "layer.kml",
                RefreshInterval = double.NaN,
            },
        };

        using var ms = new MemoryStream();
        using (var writer = new KmlWriter(ms, leaveOpen: true))
        {
            ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => writer.WriteDocument(badDoc));
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => writer.WriteDocument(new KmlDocument()));
        }

        ms.Length.ShouldBe(0);
    }

    [Test]
    public void KmzPackageReader_OpenMainKmlReader_InvalidKmlOptions_DisposesEntryStreamCleanly()
    {
        using var ms = new MemoryStream();
        using (KmzPackageWriter w = KmzPackageWriter.Create(ms, leaveOpen: true))
        {
            w.WriteMainKml(new KmlDocument { Feature = new KmlPlacemark { Name = "ok" } });
            w.Finish();
        }

        ms.Position = 0;
        using KmzPackageReader kmz = KmzPackageReader.Open(
            ms,
            new KmzPackageOptions { KmlOptions = new KmlOptions { MaxDepth = 5000 } },
            leaveOpen: true);

        Should.Throw<ArgumentOutOfRangeException>(() => kmz.OpenMainKmlReader());
    }

    [Test]
    public void KmzPackageWriter_InvalidResourcePath_WrapsInKmlExceptionAndBlocksFinish()
    {
        using var ms = new MemoryStream();
        using (KmzPackageWriter kmz = KmzPackageWriter.Create(ms, leaveOpen: true))
        {
            KmlException ex = ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() =>
                kmz.AddResource("../escape.png", [1, 2, 3]));
            ex.FailureKind.ShouldBe(KmlFailureKind.InvalidArchive);
            ex.InnerException.ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => kmz.Finish());
        }
    }

    [Test]
    public void KmlReader_InvalidWireValues_DoesNotEchoUntrustedPayload()
    {
        const string secret = "SECRET_KML_COORD_777";
        byte[] xml = Encoding.UTF8.GetBytes(
            $"<kml xmlns=\"http://www.opengis.net/kml/2.2\"><Placemark><Point><coordinates>{secret}</coordinates></Point></Placemark></kml>");

        KmlException ex = ShouldlyTestExtensions.ShouldThrowExact<KmlException>(() => KmlReader.Read(xml));
        ex.FailureKind.ShouldBe(KmlFailureKind.InvalidCoordinate);
        ex.Message.ShouldNotContain(secret, Shouldly.Case.Sensitive);
    }
}
