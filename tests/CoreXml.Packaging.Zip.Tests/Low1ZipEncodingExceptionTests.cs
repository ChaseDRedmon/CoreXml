using System.IO.Compression;
using System.Text;
using CoreXml.Packaging.Zip;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Packaging.Zip.Tests;

public sealed class Low1ZipEncodingExceptionTests
{
    public static IEnumerable<TestCaseData> UnsupportedXmlEncodingPayloads()
    {
        yield return new TestCaseData("iso-8859-1-decl", Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><root/>"));
        yield return new TestCaseData("windows-1252-decl", Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"windows-1252\"?><root/>"));
        yield return new TestCaseData("utf-16le-bom", (byte[])[0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<root/>")]);
        yield return new TestCaseData("utf-16be-bom", (byte[])[0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("<root/>")]);
        yield return new TestCaseData("utf-32le-bom", (byte[])[0xFF, 0xFE, 0x00, 0x00, .. new UTF32Encoding(false, false).GetBytes("<root/>")]);
        yield return new TestCaseData("utf-32be-bom", (byte[])[0x00, 0x00, 0xFE, 0xFF, .. new UTF32Encoding(true, false).GetBytes("<root/>")]);
    }
    [TestCaseSource(nameof(UnsupportedXmlEncodingPayloads))]
    public void Issue1320_XmlZipXmlPartReader_WrapsNotSupportedEncodingIntoXmlZipPackageException(string caseName, byte[] payload)
    {
        _ = caseName;
        byte[] zipBytes = BuildSingleEntryZip("part.xml", payload);

        using var ms = new MemoryStream(zipBytes);
        using var reader = XmlZipPackageReader.Open(ms);
        using var partReader = reader.OpenXmlReader("part.xml");

        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
        {
            while (partReader.Read())
            {
            }
        });
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidXml);
        ex.InnerException.ShouldBeOfType<NotSupportedException>();
    }
    [TestCaseSource(nameof(UnsupportedXmlEncodingPayloads))]
    public void Issue1320_XmlZipPackageReader_ReadXmlDocument_WrapsNotSupportedEncodingIntoXmlZipPackageException(string caseName, byte[] payload)
    {
        _ = caseName;
        byte[] zipBytes = BuildSingleEntryZip("part.xml", payload);

        using var ms = new MemoryStream(zipBytes);
        using var reader = XmlZipPackageReader.Open(ms);

        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => reader.ReadXmlDocument("part.xml"));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidXml);
        ex.EntryPath.ShouldBe("part.xml");
        ex.InnerException.ShouldBeOfType<NotSupportedException>();
    }

    [Test]
    public void Issue1320_OpcContentTypesAndRelationships_WrapNotSupportedEncodingIntoXmlZipPackageException()
    {
        byte[] latin1Ct = Encoding.ASCII.GetBytes(
            "<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>");
        XmlZipPackageException ctEx = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => OpcContentTypes.Parse(latin1Ct));
        ctEx.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidXml);
        ctEx.InnerException.ShouldBeOfType<NotSupportedException>();

        byte[] utf16Ct = [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<Types xmlns=\"http://schemas.openxmlformats.org/package/2006/content-types\"/>")];
        XmlZipPackageException ctBomEx = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => OpcContentTypes.Parse(utf16Ct));
        ctBomEx.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidXml);
        ctBomEx.InnerException.ShouldBeOfType<NotSupportedException>();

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

        XmlZipPackageException relsEx = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => OpcPackageReader.Open(ms));
        relsEx.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidXml);
        relsEx.InnerException.ShouldBeOfType<NotSupportedException>();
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
