using System.Text;
using System.Text.Xml;
using System.Text.Xml.Packaging.Zip;
using Xunit;

namespace SystemTextXml.Packaging.Zip.Tests;

public sealed class OpcPackageTests
{
    private const string OfficeDocRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";
    private const string WorksheetRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet";
    private const string WorkbookCt = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    private const string WorksheetCt = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";

    [Fact]
    public void OpcRoundTrip_ContentTypesAndRelationships_AndCaseInsensitiveLookup()
    {
        using var ms = new MemoryStream();
        using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddPackageRelationship("rId1", OfficeDocRel, "xl/workbook.xml");
            writer.AddPartRelationship("xl/workbook.xml", "rId1", WorksheetRel, "worksheets/sheet1.xml");
            writer.AddPart("xl/workbook.xml", WorkbookCt, "<workbook/>"u8);
            writer.AddPart("xl/worksheets/sheet1.xml", WorksheetCt, "<worksheet/>"u8);
        }

        ms.Position = 0;
        using OpcPackageReader reader = OpcPackageReader.Open(ms);
        Assert.True(reader.PartExists("[Content_Types].xml"));
        Assert.True(reader.PartExists("/XL/WORKBOOK.XML"));
        Assert.Equal(WorkbookCt, reader.ContentTypes.GetContentType("xl/workbook.xml"));
        Assert.Equal(WorksheetCt, reader.ContentTypes.GetContentType("/xl/worksheets/sheet1.xml"));

        Assert.Single(reader.PackageRelationships);
        Assert.Equal("xl/workbook.xml", reader.PackageRelationships[0].ResolvedTarget);

        IReadOnlyList<OpcRelationship> wbRels = reader.GetPartRelationships("xl/workbook.xml");
        Assert.Single(wbRels);
        Assert.Equal("xl/worksheets/sheet1.xml", wbRels[0].ResolvedTarget);
    }

    [Fact]
    public void Opc_ExternalRelationship_FailsClosedByDefault_AllowedWhenOptedIn()
    {
        using var ms = new MemoryStream();
        var allowOptions = new OpcPackageOptions { AllowExternalRelationships = true };
        using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, allowOptions, leaveOpen: true))
        {
            writer.AddPackageRelationship("rId1", OfficeDocRel, "word/document.xml");
            writer.AddPartRelationship("word/document.xml", "rIdExt", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/attachedTemplate", "https://attacker.example/template.dotm", OpcTargetMode.External);
            writer.AddPart("word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml", "<document/>"u8);
        }

        ms.Position = 0;
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => OpcPackageReader.Open(ms, leaveOpen: true));
        Assert.Equal(XmlZipPackageFailureKind.ExternalRelationshipDisallowed, ex.FailureKind);

        ms.Position = 0;
        using OpcPackageReader allowed = OpcPackageReader.Open(ms, allowOptions);
        IReadOnlyList<OpcRelationship> rels = allowed.GetPartRelationships("word/document.xml");
        Assert.Single(rels);
        Assert.Equal(OpcTargetMode.External, rels[0].TargetMode);
        Assert.Null(rels[0].ResolvedTarget);
    }

    [Fact]
    public void Opc_WriterRejectsExternalRelationshipWhenDisallowed()
    {
        using var ms = new MemoryStream();
        using OpcPackageWriter writer = OpcPackageWriter.Create(ms, leaveOpen: true);
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() =>
            writer.AddPackageRelationship("rId1", OfficeDocRel, "https://example.com/evil.xml", OpcTargetMode.External));
        Assert.Equal(XmlZipPackageFailureKind.ExternalRelationshipDisallowed, ex.FailureKind);
    }

    [Fact]
    public void Opc_InterleavedPieceParts_FailClosedByDefault_AllowedWhenOptedIn()
    {
        using var ms = new MemoryStream();
        var allowOptions = new OpcPackageOptions { AllowInterleavedPieceParts = true };
        using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, allowOptions, leaveOpen: true))
        {
            writer.AddPart("xl/worksheets/sheet1.xml/[0].piece", "application/octet-stream", "chunk0"u8);
            writer.AddPart("xl/worksheets/sheet1.xml/[1].last.piece", "application/octet-stream", "chunk1"u8);
        }

        ms.Position = 0;
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => OpcPackageReader.Open(ms, leaveOpen: true));
        Assert.Equal(XmlZipPackageFailureKind.InterleavedPiecePartDisallowed, ex.FailureKind);

        ms.Position = 0;
        using OpcPackageReader allowed = OpcPackageReader.Open(ms, allowOptions);
        Assert.True(allowed.PartExists("xl/worksheets/sheet1.xml/[0].piece"));
    }

    [Fact]
    public void Opc_RejectsDtdInContentTypesRelationshipsAndXmlParts()
    {
        // 1. DTD in worksheet part
        using (var ms = new MemoryStream())
        {
            using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, leaveOpen: true))
            {
                writer.AddPart("xl/sheet1.xml", WorksheetCt, "<!DOCTYPE x [<!ENTITY e \"boom\">]><worksheet>&e;</worksheet>"u8);
            }

            ms.Position = 0;
            using OpcPackageReader reader = OpcPackageReader.Open(ms);
            Assert.Throws<XmlZipPackageException>(() => reader.ReadPartXmlDocument("xl/sheet1.xml"));

            using XmlZipXmlPartReader partReader = reader.OpenPartXmlReader("xl/sheet1.xml");
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => { while (partReader.Read()) { } });
            Assert.Equal(XmlZipPackageFailureKind.InvalidXml, ex.FailureKind);
        }

        // 2. DTD in [Content_Types].xml
        using (var ms = new MemoryStream())
        {
            using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
            {
                writer.AddEntry(OpcContentTypes.PartPath, "<!DOCTYPE Types><Types/>"u8);
            }

            ms.Position = 0;
            XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() => OpcPackageReader.Open(ms));
            Assert.Equal(XmlZipPackageFailureKind.InvalidXml, ex.FailureKind);
        }
    }

    [Fact]
    public void Opc_StreamingLargeWorksheet_PreservesXmlSpacePreserve()
    {
        const int rowCount = 10_000;
        const string spacedValue = "  lead & trail  ";

        using var ms = new MemoryStream();
        using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddPackageRelationship("rId1", OfficeDocRel, "xl/workbook.xml");
            using XmlZipXmlPartWriter ws = writer.OpenPartXmlWriter("xl/worksheets/sheet1.xml", WorksheetCt);
            ws.XmlDeclaration();
            ws.StartElement("worksheet");
            ws.StartElement("sheetData");
            for (int r = 1; r <= rowCount; r++)
            {
                ws.StartElement("row");
                ws.Attribute("r", r.ToString(System.Globalization.CultureInfo.InvariantCulture));
                ws.StartElement("c");
                ws.Attribute("t", "inlineStr");
                ws.StartElement("is");
                ws.StartElement("t");
                if (r % 100 == 0)
                {
                    ws.Attribute("xml:space", "preserve");
                    ws.Text(spacedValue);
                }
                else
                {
                    ws.Text("val");
                }
                ws.EndElement(); // t
                ws.EndElement(); // is
                ws.EndElement(); // c
                ws.EndElement(); // row
            }
            ws.EndElement(); // sheetData
            ws.EndElement(); // worksheet
        }

        ms.Position = 0;
        using OpcPackageReader reader = OpcPackageReader.Open(ms);
        using XmlZipXmlPartReader partReader = reader.OpenPartXmlReader("xl/worksheets/sheet1.xml");
        int rowsSeen = 0;
        int spacedMatches = 0;
        while (partReader.Read())
        {
            if (partReader.TokenType == XmlTokenType.StartElement && partReader.LocalNameEquals("row"u8))
                rowsSeen++;
            else if (partReader.TokenType == XmlTokenType.Text && string.Equals(partReader.GetString(), spacedValue, StringComparison.Ordinal))
                spacedMatches++;
        }

        Assert.Equal(rowCount, rowsSeen);
        Assert.Equal(rowCount / 100, spacedMatches);
    }

    [Fact]
    public void Opc_PercentEncodedPartUriNormalization_Works()
    {
        using var ms = new MemoryStream();
        using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddPart("xl/my file.xml", WorksheetCt, "<ok/>"u8);
        }

        ms.Position = 0;
        using OpcPackageReader reader = OpcPackageReader.Open(ms);
        Assert.True(reader.PartExists("/xl/my%20file.xml"));
        Assert.Equal("<ok/>", Encoding.UTF8.GetString(reader.ReadPartBytes("/xl/my%20file.xml")));
    }

    [Theory]
    [InlineData("mailto:user@example.invalid")]
    [InlineData("data:text/plain;base64,SGVsbG8=")]
    [InlineData("javascript:alert(1)")]
    [InlineData("urn:example:target")]
    [InlineData("https://example.invalid/doc.xml")]
    public void Opc_InternalRelationship_RejectsRfc3986Schemes(string schemeTarget)
    {
        using var ms = new MemoryStream();
        using OpcPackageWriter writer = OpcPackageWriter.Create(ms, leaveOpen: true);
        XmlZipPackageException ex = Assert.Throws<XmlZipPackageException>(() =>
            writer.AddPackageRelationship("rId1", OfficeDocRel, schemeTarget, OpcTargetMode.Internal));
        Assert.Equal(XmlZipPackageFailureKind.InvalidPath, ex.FailureKind);
    }
}
