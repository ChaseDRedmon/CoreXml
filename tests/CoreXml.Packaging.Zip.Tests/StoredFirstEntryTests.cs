using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Packaging.Zip.Tests;

public sealed class StoredFirstEntryTests
{
    [TestCase("application/epub+zip")]
    [TestCase("application/vnd.oasis.opendocument.text")]
    [TestCase("application/vnd.etsi.asic-e+zip")]
    public void WriteAndValidateStoredFirstEntry_MatchesRawLocalHeaderSpec(string mediaType)
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry(mediaType);
            writer.AddEntry("META-INF/container.xml", "<container/>"u8);
            writer.Finish();
        }

        byte[] raw = ms.ToArray();
        // Verify raw local file header at offset 0: signature, flags=0, method=0, extraLen=0, exact ASCII bytes.
        BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(0, 4)).ShouldBe(0x04034B50u);
        BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(6, 2)).ShouldBe((ushort)0);
        BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(8, 2)).ShouldBe((ushort)0);
        BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(26, 2)).ShouldBe((ushort)8); // "mimetype".Length
        BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(28, 2)).ShouldBe((ushort)0); // zero extra field
        Encoding.ASCII.GetString(raw, 30, 8).ShouldBe("mimetype");
        Encoding.ASCII.GetString(raw, 38, mediaType.Length).ShouldBe(mediaType);

        ms.Position = 0;
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms);
        reader.ValidateStoredFirstEntry(mediaType);
    }

    [Test]
    public void ValidateStoredFirstEntry_RejectsWrongIndex()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry("first.xml", "<first/>"u8);
            writer.AddEntry("mimetype", "application/epub+zip"u8, CompressionLevel.NoCompression);
            writer.Finish();
        }

        ms.Position = 0;
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms);
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => reader.ValidateStoredFirstEntry("application/epub+zip"));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidStoredFirstEntry);
    }

    [Test]
    public void ValidateStoredFirstEntry_RejectsDeflatedMimetype()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry("mimetype", "application/epub+zip"u8, CompressionLevel.Fastest);
            writer.Finish();
        }

        ms.Position = 0;
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms);
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => reader.ValidateStoredFirstEntry("application/epub+zip"));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidStoredFirstEntry);
    }

    [Test]
    public void ValidateStoredFirstEntry_RejectsNonEmptyLocalExtraField()
    {
        byte[] payload = Encoding.ASCII.GetBytes("application/epub+zip");
        byte[] extra = [0x55, 0x54, 0x00, 0x00];
        byte[] raw = ZipSecurityAndLimitsTests.BuildRawZipWithSingleEntry("mimetype", payload, method: 0, externalAttrs: 0, versionMadeBy: 20, localExtra: extra);

        using var ms = new MemoryStream(raw);
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms);
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => reader.ValidateStoredFirstEntry("application/epub+zip"));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidStoredFirstEntry);
    }

    [Test]
    public void ValidateStoredFirstEntry_RejectsWrongBytes()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry("application/epub+zip\n");
            writer.Finish();
        }

        ms.Position = 0;
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms);
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => reader.ValidateStoredFirstEntry("application/epub+zip"));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidStoredFirstEntry);
    }
}
