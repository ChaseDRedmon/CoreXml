using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using System.Text.Xml.Packaging.Zip;
using Xunit;

namespace SystemTextXml.Packaging.Zip.Tests;

public sealed class StoredFirstEntryTests
{
    [Theory]
    [InlineData("application/epub+zip")]
    [InlineData("application/vnd.oasis.opendocument.text")]
    [InlineData("application/vnd.etsi.asic-e+zip")]
    public void WriteAndValidateStoredFirstEntry_MatchesRawLocalHeaderSpec(string mediaType)
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry(mediaType);
            writer.AddEntry("META-INF/container.xml", "<container/>"u8);
        }

        byte[] raw = ms.ToArray();
        // Verify raw local file header at offset 0: signature, flags=0, method=0, extraLen=0, exact ASCII bytes.
        Assert.Equal(0x04034B50u, BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(0, 4)));
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(6, 2)));
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(8, 2)));
        Assert.Equal((ushort)8, BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(26, 2))); // "mimetype".Length
        Assert.Equal((ushort)0, BinaryPrimitives.ReadUInt16LittleEndian(raw.AsSpan(28, 2))); // zero extra field
        Assert.Equal("mimetype", Encoding.ASCII.GetString(raw, 30, 8));
        Assert.Equal(mediaType, Encoding.ASCII.GetString(raw, 38, mediaType.Length));

        ms.Position = 0;
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms);
        reader.ValidateStoredFirstEntry(mediaType);
    }

    [Fact]
    public void ValidateStoredFirstEntry_RejectsWrongIndex()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry("first.xml", "<first/>"u8);
            writer.AddEntry("mimetype", "application/epub+zip"u8, CompressionLevel.NoCompression);
        }

        ms.Position = 0;
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms);
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => reader.ValidateStoredFirstEntry("application/epub+zip"));
        Assert.Equal(XmlZipPackageFailureKind.InvalidStoredFirstEntry, ex.FailureKind);
    }

    [Fact]
    public void ValidateStoredFirstEntry_RejectsDeflatedMimetype()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry("mimetype", "application/epub+zip"u8, CompressionLevel.Fastest);
        }

        ms.Position = 0;
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms);
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => reader.ValidateStoredFirstEntry("application/epub+zip"));
        Assert.Equal(XmlZipPackageFailureKind.InvalidStoredFirstEntry, ex.FailureKind);
    }

    [Fact]
    public void ValidateStoredFirstEntry_RejectsNonEmptyLocalExtraField()
    {
        byte[] payload = Encoding.ASCII.GetBytes("application/epub+zip");
        byte[] extra = [0x55, 0x54, 0x00, 0x00];
        byte[] raw = ZipSecurityAndLimitsTests.BuildRawZipWithSingleEntry("mimetype", payload, method: 0, externalAttrs: 0, versionMadeBy: 20, localExtra: extra);

        using var ms = new MemoryStream(raw);
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms);
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => reader.ValidateStoredFirstEntry("application/epub+zip"));
        Assert.Equal(XmlZipPackageFailureKind.InvalidStoredFirstEntry, ex.FailureKind);
    }

    [Fact]
    public void ValidateStoredFirstEntry_RejectsWrongBytes()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.WriteStoredFirstEntry("application/epub+zip\n");
        }

        ms.Position = 0;
        using XmlZipPackageReader reader = XmlZipPackageReader.Open(ms);
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => reader.ValidateStoredFirstEntry("application/epub+zip"));
        Assert.Equal(XmlZipPackageFailureKind.InvalidStoredFirstEntry, ex.FailureKind);
    }
}
