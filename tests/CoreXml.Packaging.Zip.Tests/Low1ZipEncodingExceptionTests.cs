using System.IO.Compression;
using System.Text;
using CoreXml.Packaging.Zip;
using Xunit;

namespace CoreXml.Packaging.Zip.Tests;

public sealed class Low1ZipEncodingExceptionTests
{
    public static TheoryData<string, byte[]> UnsupportedXmlEncodingPayloads() => new()
    {
        { "iso-8859-1-decl", Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><root/>") },
        { "windows-1252-decl", Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"windows-1252\"?><root/>") },
        { "utf-16le-bom", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<root/>")] },
        { "utf-16be-bom", [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("<root/>")] },
        { "utf-32le-bom", [0xFF, 0xFE, 0x00, 0x00, .. new UTF32Encoding(false, false).GetBytes("<root/>")] },
        { "utf-32be-bom", [0x00, 0x00, 0xFE, 0xFF, .. new UTF32Encoding(true, false).GetBytes("<root/>")] },
    };

    [Theory]
    [MemberData(nameof(UnsupportedXmlEncodingPayloads))]
    public void Issue1320_XmlZipXmlPartReader_WrapsNotSupportedEncodingIntoXmlZipPackageException(string caseName, byte[] payload)
    {
        _ = caseName;
        byte[] zipBytes = BuildSingleEntryZip("part.xml", payload);

        using var ms = new MemoryStream(zipBytes);
        using var reader = XmlZipPackageReader.Open(ms);
        using var partReader = reader.OpenXmlReader("part.xml");

        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() =>
        {
            while (partReader.Read())
            {
            }
        });
        Assert.Equal(XmlZipPackageFailureKind.InvalidXml, ex.FailureKind);
        Assert.IsType<NotSupportedException>(ex.InnerException);
    }

    [Theory]
    [MemberData(nameof(UnsupportedXmlEncodingPayloads))]
    public void Issue1320_XmlZipPackageReader_ReadXmlDocument_WrapsNotSupportedEncodingIntoXmlZipPackageException(string caseName, byte[] payload)
    {
        _ = caseName;
        byte[] zipBytes = BuildSingleEntryZip("part.xml", payload);

        using var ms = new MemoryStream(zipBytes);
        using var reader = XmlZipPackageReader.Open(ms);

        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => reader.ReadXmlDocument("part.xml"));
        Assert.Equal(XmlZipPackageFailureKind.InvalidXml, ex.FailureKind);
        Assert.Equal("part.xml", ex.EntryPath);
        Assert.IsType<NotSupportedException>(ex.InnerException);
    }

    [Fact]
    public void Issue1320_OpcContentTypesAndRelationships_WrapNotSupportedEncodingIntoXmlZipPackageException()
    {
        byte[] latin1Ct = Encoding.ASCII.GetBytes(
            "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
        XmlZipPackageException ctEx = Assert.Throws<XmlZipPackageException>(() => OpcContentTypes.Parse(latin1Ct));
        Assert.Equal(XmlZipPackageFailureKind.InvalidXml, ctEx.FailureKind);
        Assert.IsType<NotSupportedException>(ctEx.InnerException);

        byte[] utf16Ct = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>")];
        XmlZipPackageException ctBomEx = Assert.Throws<XmlZipPackageException>(() => OpcContentTypes.Parse(utf16Ct));
        Assert.Equal(XmlZipPackageFailureKind.InvalidXml, ctBomEx.FailureKind);
        Assert.IsType<NotSupportedException>(ctBomEx.InnerException);

        // OPC archive with valid [Content_Types].xml and non-UTF-8 _rels/.rels
        byte[] validCt = Encoding.UTF8.GetBytes(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"><Default Extension=\"rels\" ContentType=\"application/vnd.openxmlformats-package.relationships+xml\"/></Types>");
        byte[] latin1Rels = Encoding.ASCII.GetBytes(
            "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><Relationships xmlns=\"http://schemas.openxmlformats.org/package/2006/relationships\"/>");

        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, "[Content_Types].xml", validCt);
            WriteEntry(archive, "_rels/.rels", latin1Rels);
        }
        ms.Position = 0;

        XmlZipPackageException relsEx = Assert.Throws<XmlZipPackageException>(() => OpcPackageReader.Open(ms));
        Assert.Equal(XmlZipPackageFailureKind.InvalidXml, relsEx.FailureKind);
        Assert.IsType<NotSupportedException>(relsEx.InnerException);
    }

    private static byte[] BuildSingleEntryZip(string entryName, byte[] content)
    {
        using var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteEntry(archive, entryName, content);
        }
        return ms.ToArray();
    }

    private static void WriteEntry(ZipArchive archive, string name, byte[] content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, CompressionLevel.NoCompression);
        using Stream s = entry.Open();
        s.Write(content, 0, content.Length);
    }
}
