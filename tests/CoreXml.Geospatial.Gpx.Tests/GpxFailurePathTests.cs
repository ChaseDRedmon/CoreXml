using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Geospatial.Gpx.Tests;

[TestFixture]
public sealed class GpxFailurePathTests
{
    [Test]
    public void GpxWriter_FaultDuringStreamingWrite_AbortsBufferAndDoesNotEmitTruncatedGpx()
    {
        using var ms = new MemoryStream();
        using (var writer = new GpxWriter(ms, leaveOpen: true))
        {
            writer.WriteStartDocument();
            // Invalid latitude triggers fault during streaming WriteWaypoint;
            // Dispose must NOT call Complete() or flush partial bytes from XmlStreamBufferWriter.
            ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() =>
                writer.WriteWaypoint(new GpxPoint { Latitude = 999.0, Longitude = 0.0 }));
        }

        ms.Length.ShouldBe(0);
    }

    [Test]
    public void GpxWriter_InvalidBoundsInMetadata_PreValidatesAndAbortsOnDispose()
    {
        using var ms = new MemoryStream();
        using (var writer = new GpxWriter(ms, leaveOpen: true))
        {
            writer.WriteStartDocument();
            ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() =>
                writer.WriteMetadata(new GpxMetadata
                {
                    Name = "BadBounds",
                    Bounds = new GpxBounds { MinLatitude = 50, MinLongitude = 0, MaxLatitude = 10, MaxLongitude = 10 },
                }));
        }

        ms.Length.ShouldBe(0);
    }

    [Test]
    public void GpxReader_UndeclaredPrefix_WrapsInGpxException()
    {
        byte[] xml = "<unk:gpx version=\"1.1\" creator=\"t\"/>"u8.ToArray();
        using var reader = new GpxReader(xml);

        GpxException ex = ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() =>
            reader.ReadDocument());
        ex.FailureKind.ShouldBe(GpxFailureKind.InvalidXml);
        ex.InnerException.ShouldBeNull();
    }

    [Test]
    public void GpxWriter_FaultInRouteTrackOrNonFiniteDop_AbortsWithZeroBytesAndBlocksReuse()
    {
        using (var msRoute = new MemoryStream())
        {
            using (var writer = new GpxWriter(msRoute, leaveOpen: true))
            {
                writer.WriteStartDocument();
                var badRoute = new GpxRoute { Name = "R1" };
                badRoute.Points.Add(new GpxPoint { Latitude = 10, Longitude = 10, Hdop = double.NaN });
                ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => writer.WriteRoute(badRoute));
                ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
                    writer.WriteWaypoint(new GpxPoint { Latitude = 0, Longitude = 0 }));
            }
            msRoute.Length.ShouldBe(0);
        }

        using (var msTrack = new MemoryStream())
        {
            using (var writer = new GpxWriter(msTrack, leaveOpen: true))
            {
                writer.WriteStartDocument();
                var seg = new GpxTrackSegment();
                seg.Points.Add(new GpxPoint { Latitude = 10, Longitude = 10, Vdop = double.PositiveInfinity });
                var badTrack = new GpxTrack { Name = "T1" };
                badTrack.Segments.Add(seg);
                ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => writer.WriteTrack(badTrack));
            }
            msTrack.Length.ShouldBe(0);
        }
    }

    [Test]
    public void GpxWriter_CtorInvalidMaxDepth_ThrowsCleanlyWithoutLeaking()
    {
        using var ms = new MemoryStream();
        Should.Throw<ArgumentOutOfRangeException>(() =>
            new GpxWriter(ms, new GpxOptions { MaxDepth = 5000 }, leaveOpen: true));
    }

    [Test]
    public void GpxReader_InvalidWireValues_DoesNotEchoUntrustedPayload()
    {
        const string secret = "SECRET_GPX_VALUE_987";
        byte[] xml = Encoding.UTF8.GetBytes($"<gpx xmlns=\"http://www.topografix.com/GPX/1/1\" version=\"{secret}\" creator=\"c\"/>");
        using var reader = new GpxReader(xml);
        GpxException ex = ShouldlyTestExtensions.ShouldThrowExact<GpxException>(() => reader.ReadDocument());
        ex.FailureKind.ShouldBe(GpxFailureKind.InvalidStructure);
        ex.Message.ShouldNotContain(secret, Shouldly.Case.Sensitive);
    }
}
