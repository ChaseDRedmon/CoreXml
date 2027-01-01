using System.IO.Compression;
using System.Text;
using CoreXml.Packaging.Zip;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.S1000D.Tests;

public sealed class S1000DFailurePathTests
{
    private const string SampleDmc = "DMC-AEROX-A-29-10-00-00A-040A-A_00001-00_EN-US.XML";

    [Test]
    public void CsdbPackageReader_CorruptDeflateEntry_WrapsInvalidDataExceptionInS1000DException()
    {
        byte[] zipBytes = BuildZipWithCorruptDeflateEntry(
            SampleDmc,
            Encoding.UTF8.GetBytes("<dmodule><identAndStatusSection><dmStatus/></identAndStatusSection><content><description>secret-tail-marker</description></content></dmodule>"));

        using var ms = new MemoryStream(zipBytes);
        using CsdbPackageReader reader = CsdbPackageReader.OpenZip(ms);

        S1000DException ex = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() =>
            reader.ReadAssetBytes(SampleDmc, 65536));

        ex.FailureKind.ShouldBe(S1000DFailureKind.InvalidPackage);
        ex.InnerException.ShouldBeNull();
        ex.Message.ShouldNotContain(SampleDmc, Shouldly.Case.Sensitive);
    }

    [Test]
    public void CsdbPackageReader_CorruptDeflateCatalog_WrapsInvalidDataExceptionOnOpenZip()
    {
        byte[] zipBytes = BuildZipWithCorruptDeflateEntry(
            "catalog.xml",
            Encoding.UTF8.GetBytes("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><system systemId=\"urn:s1000d:x\" uri=\"entities/x.ent\"/></catalog>"));

        using var ms = new MemoryStream(zipBytes);
        S1000DException ex = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() =>
            CsdbPackageReader.OpenZip(ms));

        ex.FailureKind.ShouldBe(S1000DFailureKind.InvalidPackage);
        ex.InnerException.ShouldBeNull();
    }

    [Test]
    public void CsdbPackageReader_NonZipBytes_WrapsInPrivacySafeS1000DException()
    {
        using var ms = new MemoryStream("NOT_A_ZIP_SECRET_MARKER"u8.ToArray());
        S1000DException ex = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() =>
            CsdbPackageReader.OpenZip(ms));

        ex.FailureKind.ShouldBe(S1000DFailureKind.InvalidPackage);
        ex.InnerException.ShouldBeNull();
        ex.Message.ShouldNotContain("NOT_A_ZIP_SECRET_MARKER", Shouldly.Case.Sensitive);
    }

    private static byte[] BuildZipWithCorruptDeflateEntry(string entryName, byte[] payload)
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry(entryName, payload, CompressionLevel.Optimal);
            writer.Finish();
        }

        byte[] bytes = ms.ToArray();
        int dataOffset = 30 + Encoding.UTF8.GetByteCount(entryName);
        for (int i = dataOffset; i < Math.Min(bytes.Length, dataOffset + 8); i++)
            bytes[i] ^= 0xFF;
        return bytes;
    }
}
