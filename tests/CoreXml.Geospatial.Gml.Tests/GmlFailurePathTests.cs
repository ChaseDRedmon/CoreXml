using System.Text;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Geospatial.Gml.Tests;

[TestFixture]
public sealed class GmlFailurePathTests
{
    [Test]
    public void GmlPosListChunkDecoder_FinalBlockExceedingMaxTokenBytes_ThrowsLimitExceeded()
    {
        var decoder = new GmlPosListChunkDecoder(new GmlCoordinateOptions { MaxTokenBytes = 16, AllowNonFinite = false });
        byte[] hugeFinalToken = Encoding.UTF8.GetBytes("12345678901234567890");
        double[] dest = new double[4];

        GmlException ex = ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() =>
            decoder.Decode(hugeFinalToken, isFinalBlock: true, dest, out _, out _));

        ex.FailureKind.ShouldBe(GmlFailureKind.LimitExceeded);
        ex.Message.ShouldNotContain("12345678901234567890", Shouldly.Case.Sensitive);
    }

    [Test]
    public void GmlPosListChunkDecoder_InvalidToken_DoesNotEchoUntrustedWirePayload()
    {
        var decoder = new GmlPosListChunkDecoder(new GmlCoordinateOptions { MaxTokenBytes = 64, AllowNonFinite = false });
        const string secret = "SECRET_WIRE_TOKEN_991";
        double[] dest = new double[4];

        GmlException ex = ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() =>
            decoder.Decode(Encoding.UTF8.GetBytes(secret), isFinalBlock: true, dest, out _, out _));

        ex.FailureKind.ShouldBe(GmlFailureKind.InvalidCoordinate);
        ex.Message.ShouldNotContain(secret, Shouldly.Case.Sensitive);
    }

    [Test]
    public void GmlCoordinateStreamReader_UndeclaredNamespacePrefix_WrapsInGmlException()
    {
        byte[] xml = "<unk:posList>1.0 2.0</unk:posList>"u8.ToArray();
        using var ms = new MemoryStream(xml);
        using var reader = new GmlCoordinateStreamReader(ms);

        GmlException ex = ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() =>
            reader.MoveNextPosList());
        ex.FailureKind.ShouldBe(GmlFailureKind.InvalidXml);
        ex.InnerException.ShouldBeNull();
    }

    [Test]
    public void GmlCoordinateStreamReader_InvalidXmlnsDeclaration_WrapsInGmlException()
    {
        // Reserved xml prefix bound to wrong namespace triggers Utf8XmlNamespaceResolver.Declare failure.
        byte[] xml = "<posList xmlns:xml=\"urn:wrong\">1.0 2.0</posList>"u8.ToArray();
        using var ms = new MemoryStream(xml);
        using var reader = new GmlCoordinateStreamReader(ms);

        GmlException ex = ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() =>
            reader.MoveNextPosList());
        ex.FailureKind.ShouldBe(GmlFailureKind.InvalidXml);
        ex.InnerException.ShouldBeNull();
    }

    [Test]
    public void GmlCoordinateStreamReader_Dispose_IsolatesThrowingStreamAndDoubleDisposeIsSafe()
    {
        using var stream = new ThrowOnDisposeStream("<gml:posList xmlns:gml=\"http://www.opengis.net/gml/3.2\">1.0 2.0</gml:posList>"u8.ToArray());
        var reader = new GmlCoordinateStreamReader(stream, leaveOpen: false);
        reader.MoveNextPosList().ShouldBeTrue();

        Should.Throw<IOException>(() => reader.Dispose());
        stream.DisposeCount.ShouldBe(1);
        Should.NotThrow(() => reader.Dispose());
    }

    [Test]
    public void GmlCoordinateStreamReader_InvalidSrsDimension_DoesNotEchoUntrustedValue()
    {
        const string secret = "SECRET_DIM_42";
        byte[] xml = Encoding.UTF8.GetBytes($"<gml:posList xmlns:gml=\"http://www.opengis.net/gml/3.2\" srsDimension=\"{secret}\">1.0 2.0</gml:posList>");
        using var ms = new MemoryStream(xml);
        using var reader = new GmlCoordinateStreamReader(ms);

        GmlException ex = ShouldlyTestExtensions.ShouldThrowExact<GmlException>(() =>
            reader.MoveNextPosList());
        ex.FailureKind.ShouldBe(GmlFailureKind.InvalidCoordinate);
        ex.Message.ShouldNotContain(secret, Shouldly.Case.Sensitive);
    }

    private sealed class ThrowOnDisposeStream(byte[] data) : MemoryStream(data)
    {
        public int DisposeCount { get; private set; }

        protected override void Dispose(bool disposing)
        {
            DisposeCount++;
            base.Dispose(disposing);
            if (DisposeCount == 1)
                throw new IOException("Simulated stream dispose failure");
        }
    }
}
