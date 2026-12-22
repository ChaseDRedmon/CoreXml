using System.Text;
using System.Text.Xml.Catalogs;
using System.Text.Xml.DtdInfoset;
using System.Text.Xml.Epub;
using System.Text.Xml.Packaging.Zip;
using System.Text.Xml.Publishing;

namespace SystemTextXml.PublishSmoke;

internal static partial class AotGateProgram
{
    private static void VerifyS4_4PublishingAndEpub()
    {
        // 1. System.Text.Xml.Epub: OCF stored-first EPUB 3.3 + Accessibility 1.1 + Font de-obfuscation
        using (var epubStream = new MemoryStream())
        {
            using (XmlZipPackageWriter writer = XmlZipPackageWriter.Create(epubStream, leaveOpen: true))
            {
                writer.WriteStoredFirstEntry("application/epub+zip");
                writer.AddEntry("META-INF/container.xml",
                    """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <container version="1.0" xmlns="urn:oasis:names:tc:opendocument:xmlns:container">
                      <rootfiles><rootfile full-path="EPUB/package.opf" media-type="application/oebps-package+xml"/></rootfiles>
                    </container>
                    """u8);
                writer.AddEntry("EPUB/package.opf",
                    """
                    <?xml version="1.0" encoding="UTF-8"?>
                    <package xmlns="http://www.idpf.org/2007/opf" version="3.0" unique-identifier="uid">
                      <metadata xmlns:dc="http://purl.org/dc/elements/1.1/">
                        <dc:identifier id="uid">urn:uuid:12345678-1234-1234-1234-1234567890ab</dc:identifier>
                        <dc:title>AOT EPUB</dc:title>
                        <dc:language>en</dc:language>
                        <meta property="schema:accessMode">textual</meta>
                        <meta property="schema:accessibilityFeature">structuralNavigation</meta>
                        <meta property="schema:accessibilityHazard">none</meta>
                        <meta property="schema:accessibilitySummary">AOT synthetic EPUB.</meta>
                      </metadata>
                      <manifest>
                        <item id="nav" href="nav.xhtml" media-type="application/xhtml+xml" properties="nav"/>
                        <item id="ch1" href="ch1.xhtml" media-type="application/xhtml+xml"/>
                      </manifest>
                      <spine><itemref idref="ch1"/></spine>
                    </package>
                    """u8);
                writer.AddEntry("EPUB/nav.xhtml",
                    """
                    <html xmlns="http://www.w3.org/1999/xhtml" xmlns:epub="http://www.idpf.org/2007/ops">
                      <head><title>TOC</title></head>
                      <body><nav epub:type="toc"><ol><li><a href="ch1.xhtml">Ch 1</a></li></ol></nav></body>
                    </html>
                    """u8);
                writer.AddEntry("EPUB/ch1.xhtml",
                    """
                    <html xmlns="http://www.w3.org/1999/xhtml"><head><title>Ch 1</title></head><body><svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10"><script>x()</script><circle r="3"/></svg></body></html>
                    """u8);
                writer.Finish();
            }

            epubStream.Position = 0;
            using EpubPackage pkg = EpubPackage.Open(epubStream);
            EpubValidationResult val = EpubValidator.Validate(pkg, new EpubValidationOptions { RequireAccessibilityMetadata = true });
            Require(val.IsValid && val.RequiresDownstreamHtmlSanitizationAndCsp && val.AccessibilityReport.IsConformant && val.SanitizedSvgs.Count == 1, "EPUB 3.3 AOT validation failed");
        }

        byte[] sampleFont = new byte[1200];
        sampleFont[0] = 0x4F;
        sampleFont[1100] = 0x7A;
        byte[] idpfOb = EpubFontDeobfuscator.DeobfuscateIdpf(sampleFont, "urn:uuid:12345678-1234-1234-1234-1234567890ab");
        byte[] idpfBack = EpubFontDeobfuscator.DeobfuscateIdpf(idpfOb, "urn:uuid:12345678-1234-1234-1234-1234567890ab");
        Require(idpfBack.AsSpan().SequenceEqual(sampleFont), "EpubFontDeobfuscator IDPF AOT mismatch");

        // 2. System.Text.Xml.Publishing: ONIX 3.1 streaming + DITA + DocBook + JATS/Crossref/DataCite
        byte[] onix = """
            <ONIXMessage release="3.1">
              <Header><Sender><SenderName>AOT</SenderName></Sender></Header>
              <Product><RecordReference>A1</RecordReference><DescriptiveDetail><TitleDetail><TitleElement><TitleText>T</TitleText></TitleElement></TitleDetail><ProductFormFeature><ProductFormFeatureType>09</ProductFormFeatureType><ProductFormFeatureValue>03</ProductFormFeatureValue></ProductFormFeature></DescriptiveDetail></Product>
            </ONIXMessage>
            """u8.ToArray();
        using (var ms = new MemoryStream(onix))
        using (OnixFeedReader reader = OnixFeedReader.Open(ms))
        {
            Require(reader.TryReadNextProduct(out OnixProductRecord? rec) && rec is { Accessibility.MeetsEaaBaseline: true }, "ONIX 3.1 AOT streaming failed");
        }

        byte[] ditaCat = """<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public"><public publicId="-//STX//DTD DITA Map//EN" uri="map.dtd"/></catalog>"""u8.ToArray();
        var ditaDtdRes = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["map.dtd"] = "<!ATTLIST map class CDATA \"- map/map \">"u8.ToArray() };
        var ditaFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["m.ditamap"] = "<!DOCTYPE map PUBLIC \"-//STX//DTD DITA Map//EN\" \"http://example.invalid/map.dtd\"><map title=\"AOT\"><topicref href=\"t.dita\"/></map>"u8.ToArray(),
            ["t.dita"] = "<topic id=\"t\"><title>T</title></topic>"u8.ToArray(),
        };
#pragma warning disable STX8201 // In-memory dictionary lookup in AOT smoke harness
        var ditaResolver = new DitaMapResolver(
            u => ditaFiles.TryGetValue(u, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new DitaMapOptions { DtdResolver = CatalogJailedDtdResolver.FromInMemoryCatalog(ditaCat, ditaDtdRes) });
#pragma warning restore STX8201
        DitaResolvedMap ditaMap = ditaResolver.Resolve("m.ditamap");
        Require(string.Equals(ditaMap.RootClass, "- map/map ", StringComparison.Ordinal) && ditaMap.Topics.Count == 1, "DITA AOT resolve failed");

        var dbFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal) { ["c.xml"] = "<chapter xmlns=\"http://docbook.org/ns/docbook\"><title>C</title><para>ok</para></chapter>"u8.ToArray() };
        var dbInc = new CatalogIncludeResolver(XmlCatalog.Parse("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><uri name=\"c.xml\" uri=\"c.xml\"/></catalog>"), k => dbFiles.TryGetValue(k, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null);
        DocBookProcessResult dbRes = DocBookAssemblyProcessor.Process(
            "<book xmlns=\"http://docbook.org/ns/docbook\" xmlns:xi=\"http://www.w3.org/2001/XInclude\"><title>B</title><xi:include href=\"c.xml\"/></book>"u8,
            dbInc);
        Require(dbRes.IsValid, "DocBook AOT XInclude/RNG failed");

        byte[] dc = """
            <resource xmlns="http://datacite.org/schema/kernel-4">
              <identifier identifierType="DOI">10.5555/aot</identifier>
              <creators><creator><creatorName>AOT</creatorName></creator></creators>
              <titles><title>T</title></titles>
              <publisher>P</publisher>
              <publicationYear>2026</publicationYear>
              <resourceType resourceTypeGeneral="Dataset">Dataset</resourceType>
            </resource>
            """u8.ToArray();
        Require(PublishingProfileValidator.Validate(dc, PublishingProfileKind.DataCite46).IsValid, "DataCite 4.6 AOT check failed");

        Console.WriteLine("  OK System.Text.Xml.Epub + System.Text.Xml.Publishing (EPUB 3.3 + a11y + de-obfuscation + ONIX 3.1 + DITA + DocBook + DataCite)");
    }
}
