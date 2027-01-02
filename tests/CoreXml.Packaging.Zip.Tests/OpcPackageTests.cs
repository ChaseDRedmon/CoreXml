using System.Text;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Packaging.Zip.Tests;

public sealed class OpcPackageTests
{
    private const string OfficeDocRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument";
    private const string WorksheetRel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet";
    private const string WorkbookCt = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml";
    private const string WorksheetCt = "application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml";

    [Test]
    public void OpcRoundTrip_ContentTypesAndRelationships_AndCaseInsensitiveLookup()
    {
        using var ms = new MemoryStream();
        using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddPackageRelationship("rId1", OfficeDocRel, "xl/workbook.xml");
            writer.AddPartRelationship("xl/workbook.xml", "rId1", WorksheetRel, "worksheets/sheet1.xml");
            writer.AddPart("xl/workbook.xml", WorkbookCt, "<workbook/>"u8);
            writer.AddPart("xl/worksheets/sheet1.xml", WorksheetCt, "<worksheet/>"u8);
            writer.Finish();
        }

        ms.Position = 0;
        using OpcPackageReader reader = OpcPackageReader.Open(ms);
        reader.PartExists("[Content_Types].xml").ShouldBeTrue();
        reader.PartExists("/XL/WORKBOOK.XML").ShouldBeTrue();
        reader.ContentTypes.GetContentType("xl/workbook.xml").ShouldBe(WorkbookCt);
        reader.ContentTypes.GetContentType("/xl/worksheets/sheet1.xml").ShouldBe(WorksheetCt);

        reader.PackageRelationships.ShouldHaveSingleItem();
        reader.PackageRelationships[0].ResolvedTarget.ShouldBe("xl/workbook.xml");

        IReadOnlyList<OpcRelationship> wbRels = reader.GetPartRelationships("xl/workbook.xml");
        wbRels.ShouldHaveSingleItem();
        wbRels[0].ResolvedTarget.ShouldBe("xl/worksheets/sheet1.xml");
    }

    [Test]
    public void Opc_ExternalRelationship_FailsClosedByDefault_AllowedWhenOptedIn()
    {
        using var ms = new MemoryStream();
        var allowOptions = new OpcPackageOptions { AllowExternalRelationships = true };
        using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, allowOptions, leaveOpen: true))
        {
            writer.AddPackageRelationship("rId1", OfficeDocRel, "word/document.xml");
            writer.AddPartRelationship("word/document.xml", "rIdExt", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/attachedTemplate", "https://attacker.example/template.dotm", OpcTargetMode.External);
            writer.AddPart("word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml", "<document/>"u8);
            writer.Finish();
        }

        ms.Position = 0;
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => OpcPackageReader.Open(ms, leaveOpen: true));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.ExternalRelationshipDisallowed);

        ms.Position = 0;
        using OpcPackageReader allowed = OpcPackageReader.Open(ms, allowOptions);
        IReadOnlyList<OpcRelationship> rels = allowed.GetPartRelationships("word/document.xml");
        rels.ShouldHaveSingleItem();
        rels[0].TargetMode.ShouldBe(OpcTargetMode.External);
        rels[0].ResolvedTarget.ShouldBeNull();
    }

    [Test]
    public void Opc_WriterRejectsExternalRelationshipWhenDisallowed()
    {
        using var ms = new MemoryStream();
        using OpcPackageWriter writer = OpcPackageWriter.Create(ms, leaveOpen: true);
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            writer.AddPackageRelationship("rId1", OfficeDocRel, "https://example.com/evil.xml", OpcTargetMode.External));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.ExternalRelationshipDisallowed);
    }

    [Test]
    public void Opc_InterleavedPieceParts_FailClosedByDefault_AllowedWhenOptedIn()
    {
        using var ms = new MemoryStream();
        var allowOptions = new OpcPackageOptions { AllowInterleavedPieceParts = true };
        using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, allowOptions, leaveOpen: true))
        {
            writer.AddPart("xl/worksheets/sheet1.xml/[0].piece", "application/octet-stream", "chunk0"u8);
            writer.AddPart("xl/worksheets/sheet1.xml/[1].last.piece", "application/octet-stream", "chunk1"u8);
            writer.Finish();
        }

        ms.Position = 0;
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => OpcPackageReader.Open(ms, leaveOpen: true));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InterleavedPiecePartDisallowed);

        ms.Position = 0;
        using OpcPackageReader allowed = OpcPackageReader.Open(ms, allowOptions);
        allowed.PartExists("xl/worksheets/sheet1.xml/[0].piece").ShouldBeTrue();
    }

    [Test]
    public void Opc_RejectsDtdInContentTypesRelationshipsAndXmlParts()
    {
        // 1. DTD in worksheet part
        using (var ms = new MemoryStream())
        {
            using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, leaveOpen: true))
            {
                writer.AddPart("xl/sheet1.xml", WorksheetCt, "<!DOCTYPE x [<!ENTITY e \"boom\">]><worksheet>&e;</worksheet>"u8);
                writer.Finish();
            }

            ms.Position = 0;
            using OpcPackageReader reader = OpcPackageReader.Open(ms);
            ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => reader.ReadPartXmlDocument("xl/sheet1.xml"));

            using XmlZipXmlPartReader partReader = reader.OpenPartXmlReader("xl/sheet1.xml");
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => { while (partReader.Read()) { } });
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidXml);
        }

        // 2. DTD in [Content_Types].xml
        using (var ms = new MemoryStream())
        {
            using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
            {
                writer.AddEntry(OpcContentTypes.PartPath, "<!DOCTYPE Types><Types/>"u8);
                writer.Finish();
            }

            ms.Position = 0;
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => OpcPackageReader.Open(ms));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidXml);
        }
    }

    [Test]
    public void Opc_StreamingLargeWorksheet_PreservesXmlSpacePreserve()
    {
        const int rowCount = 10_000;
        const string spacedValue = "  lead & trail  ";

        using var ms = new MemoryStream();
        using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddPackageRelationship("rId1", OfficeDocRel, "xl/workbook.xml");
            using (XmlZipXmlPartWriter ws = writer.OpenPartXmlWriter("xl/worksheets/sheet1.xml", WorksheetCt))
            {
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
                ws.Complete();
            }
            writer.Finish();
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

        rowsSeen.ShouldBe(rowCount);
        spacedMatches.ShouldBe(rowCount / 100);
    }

    [Test]
    public void Opc_PercentEncodedPartUriNormalization_Works()
    {
        using var ms = new MemoryStream();
        using (OpcPackageWriter writer = OpcPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddPart("xl/my file.xml", WorksheetCt, "<ok/>"u8);
            writer.Finish();
        }

        ms.Position = 0;
        using OpcPackageReader reader = OpcPackageReader.Open(ms);
        reader.PartExists("/xl/my%20file.xml").ShouldBeTrue();
        Encoding.UTF8.GetString(reader.ReadPartBytes("/xl/my%20file.xml")).ShouldBe("<ok/>");
    }
    [TestCase("mailto:user@example.invalid")]
    [TestCase("data:text/plain;base64,SGVsbG8=")]
    [TestCase("javascript:alert(1)")]
    [TestCase("urn:example:target")]
    [TestCase("https://example.invalid/doc.xml")]
    public void Opc_InternalRelationship_RejectsRfc3986Schemes(string schemeTarget)
    {
        using var ms = new MemoryStream();
        using OpcPackageWriter writer = OpcPackageWriter.Create(ms, leaveOpen: true);
        XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            writer.AddPackageRelationship("rId1", OfficeDocRel, schemeTarget, OpcTargetMode.Internal));
        ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidPath);
    }

    [Test]
    public void Opc_Relationships_XmlnsShadowingOfTargetModeAndTarget_NeverBypassesExternalGuard()
    {
        const string validContentTypes = """
            <?xml version="1.0" encoding="utf-8"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
            </Types>
            """;

        const string shadowedRels = """
            <?xml version="1.0" encoding="utf-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1"
                            Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/attachedTemplate"
                            Target="https://evil.example/payload.dotm"
                            TargetMode="External"
                            xmlns:TargetMode="Internal"
                            xmlns:Target="word/document.xml"/>
            </Relationships>
            """;

        // 1. Package-level _rels/.rels: must fail closed with ExternalRelationshipDisallowed by default,
        // and preserve External + original Target when AllowExternalRelationships is true.
        using (var ms = BuildRawOpcArchive((OpcPackageReader.PackageRelationshipsPartPath, shadowedRels), validContentTypes))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => OpcPackageReader.Open(ms, leaveOpen: true));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.ExternalRelationshipDisallowed);

            ms.Position = 0;
            using OpcPackageReader allowed = OpcPackageReader.Open(ms, new OpcPackageOptions { AllowExternalRelationships = true });
            OpcRelationship rel = allowed.PackageRelationships.ShouldHaveSingleItem();
            rel.TargetMode.ShouldBe(OpcTargetMode.External);
            rel.Target.ShouldBe("https://evil.example/payload.dotm");
            rel.ResolvedTarget.ShouldBeNull();
        }

        // 2. Per-part word/_rels/document.xml.rels: same fail-closed behavior.
        using (var ms = BuildRawOpcArchive(("word/_rels/document.xml.rels", shadowedRels), validContentTypes, ("word/document.xml", "<document/>")))
        {
            XmlZipPackageException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => OpcPackageReader.Open(ms, leaveOpen: true));
            ex.FailureKind.ShouldBe(XmlZipPackageFailureKind.ExternalRelationshipDisallowed);

            ms.Position = 0;
            using OpcPackageReader allowed = OpcPackageReader.Open(ms, new OpcPackageOptions { AllowExternalRelationships = true });
            OpcRelationship rel = allowed.GetPartRelationships("word/document.xml").ShouldHaveSingleItem();
            rel.TargetMode.ShouldBe(OpcTargetMode.External);
            rel.Target.ShouldBe("https://evil.example/payload.dotm");
        }
    }
    [TestCase("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships" xmlns:x="urn:shadow"><Relationship Id="rId1" Type="urn:t" Target="https://evil.example/t" TargetMode="External" x:TargetMode="Internal"/></Relationships>""")]
    [TestCase("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships" xmlns:x="urn:shadow"><Relationship Id="rId1" Type="urn:t" Target="https://evil.example/t" TargetMode="External" x:Target="word/document.xml"/></Relationships>""")]
    [TestCase("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships" xmlns:x="urn:shadow"><Relationship x:Id="rId1" Id="rId1" Type="urn:t" Target="word/document.xml"/></Relationships>""")]
    [TestCase("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships" xmlns:x="urn:shadow"><Relationship Id="rId1" x:Type="urn:other" Type="urn:t" Target="word/document.xml"/></Relationships>""")]
    [TestCase("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="urn:t" Target="word/document.xml" Unexpected="1"/></Relationships>""")]
    [TestCase("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships" Extra="1"/>""")]
    [TestCase("""<Relationships><Relationship Id="rId1" Type="urn:t" Target="word/document.xml"/></Relationships>""")]
    [TestCase("""<Relationships xmlns="http://evil.example/relationships"><Relationship Id="rId1" Type="urn:t" Target="word/document.xml"/></Relationships>""")]
    [TestCase("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship xmlns="" Id="rId1" Type="urn:t" Target="word/document.xml"/></Relationships>""")]
    [TestCase("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><x:Relationship xmlns:x="http://evil.example/relationships" Id="rId1" Type="urn:t" Target="word/document.xml"/></Relationships>""")]
    [TestCase("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="urn:t" Target="word/document.xml"><Nested/></Relationship></Relationships>""")]
    [TestCase("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Wrapper><Relationship Id="rId1" Type="urn:t" Target="word/document.xml"/></Wrapper></Relationships>""")]
    [TestCase("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="urn:t" Target="word/document.xml">non-whitespace</Relationship></Relationships>""")]
    [TestCase("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="urn:t" Target="word/document.xml"><![CDATA[payload]]></Relationship></Relationships>""")]
    public void Opc_Relationships_RejectsPrefixedAttributesWrongNamespacesNestedElementsAndText(string badRelsXml)
    {
        const string validContentTypes = """
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
            </Types>
            """;

        using var ms = BuildRawOpcArchive((OpcPackageReader.PackageRelationshipsPartPath, badRelsXml), validContentTypes, ("word/document.xml", "<document/>"));
        XmlZipPackageException exDefault = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => OpcPackageReader.Open(ms, leaveOpen: true));
        exDefault.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidRelationships);

        ms.Position = 0;
        XmlZipPackageException exAllowExt = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            OpcPackageReader.Open(ms, new OpcPackageOptions { AllowExternalRelationships = true }, leaveOpen: true));
        exAllowExt.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidRelationships);
    }
    [TestCase("""<Types><Default Extension="xml" ContentType="application/xml"/></Types>""")]
    [TestCase("""<Types xmlns="http://evil.example/content-types"><Default Extension="xml" ContentType="application/xml"/></Types>""")]
    [TestCase("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default xmlns="" Extension="xml" ContentType="application/xml"/></Types>""")]
    [TestCase("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><x:Override xmlns:x="http://evil.example/content-types" PartName="/a.xml" ContentType="application/xml"/></Types>""")]
    [TestCase("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="xml" ContentType="application/xml"><Nested/></Default></Types>""")]
    [TestCase("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Override PartName="/a.xml" ContentType="application/xml"><Nested/></Override></Types>""")]
    [TestCase("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Unknown Extension="xml" ContentType="application/xml"/></Types>""")]
    [TestCase("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types" xmlns:x="urn:shadow"><Default Extension="xml" ContentType="application/xml" x:ContentType="text/plain"/></Types>""")]
    [TestCase("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types" xmlns:x="urn:shadow"><Default Extension="xml" x:Extension="rels" ContentType="application/xml"/></Types>""")]
    [TestCase("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types" xmlns:x="urn:shadow"><Override PartName="/a.xml" x:PartName="/b.xml" ContentType="application/xml"/></Types>""")]
    [TestCase("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="xml" ContentType="application/xml" Unexpected="1"/></Types>""")]
    [TestCase("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Override PartName="/a.xml" ContentType="application/xml" Unexpected="1"/></Types>""")]
    [TestCase("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types" Extra="1"/>""")]
    [TestCase("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="xml" ContentType="application/xml">text</Default></Types>""")]
    [TestCase("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Override PartName="/a.xml" ContentType="application/xml"><![CDATA[data]]></Override></Types>""")]
    public void Opc_ContentTypes_RejectsWrongNamespacesNestedElementsPrefixedAttributesAndText(string badContentTypesXml)
    {
        XmlZipPackageException directEx = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() =>
            OpcContentTypes.Parse(Encoding.UTF8.GetBytes(badContentTypesXml)));
        directEx.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidContentTypes);

        using var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry(OpcContentTypes.PartPath, Encoding.UTF8.GetBytes(badContentTypesXml));
            writer.Finish();
        }

        ms.Position = 0;
        XmlZipPackageException pkgEx = ShouldlyTestExtensions.ShouldThrowExact<XmlZipPackageException>(() => OpcPackageReader.Open(ms));
        pkgEx.FailureKind.ShouldBe(XmlZipPackageFailureKind.InvalidContentTypes);
    }

    [Test]
    public void Opc_PrefixedElementsBoundToOfficialEcma376Namespaces_AndXmlnsShadowAttrsOnContentTypes_WorkCorrectly()
    {
        const string prefixedContentTypes = """
            <?xml version="1.0" encoding="utf-8"?>
            <ct:Types xmlns:ct="http://schemas.openxmlformats.org/package/2006/content-types">
              <ct:Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml" xmlns:ContentType="text/plain"/>
              <ct:Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml" xmlns:PartName="/shadow.xml"/>
            </ct:Types>
            """;

        const string prefixedRels = """
            <?xml version="1.0" encoding="utf-8"?>
            <r:Relationships xmlns:r="http://schemas.openxmlformats.org/package/2006/relationships">
              <r:Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
            </r:Relationships>
            """;

        using var ms = BuildRawOpcArchive((OpcPackageReader.PackageRelationshipsPartPath, prefixedRels), prefixedContentTypes, ("xl/workbook.xml", "<workbook/>"));
        using OpcPackageReader reader = OpcPackageReader.Open(ms);
        reader.ContentTypes.GetContentType("_rels/.rels").ShouldBe("application/vnd.openxmlformats-package.relationships+xml");
        reader.ContentTypes.GetContentType("xl/workbook.xml").ShouldBe(WorkbookCt);
        reader.ContentTypes.GetContentType("shadow.xml").ShouldBeNull();
        OpcRelationship rel = reader.PackageRelationships.ShouldHaveSingleItem();
        rel.ResolvedTarget.ShouldBe("xl/workbook.xml");
    }

    private static MemoryStream BuildRawOpcArchive(
        (string Path, string Xml) relsPart,
        string contentTypesXml,
        params (string Path, string Content)[] extraParts)
    {
        var ms = new MemoryStream();
        using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            writer.AddEntry(OpcContentTypes.PartPath, Encoding.UTF8.GetBytes(contentTypesXml));
            writer.AddEntry(relsPart.Path, Encoding.UTF8.GetBytes(relsPart.Xml));
            foreach ((string path, string content) in extraParts)
            {
                writer.AddEntry(path, Encoding.UTF8.GetBytes(content));
            }
            writer.Finish();
        }
        ms.Position = 0;
        return ms;
    }
}
