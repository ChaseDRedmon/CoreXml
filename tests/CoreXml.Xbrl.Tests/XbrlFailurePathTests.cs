using System.Buffers;
using System.IO.Compression;
using System.Text;
using CoreXml.Catalogs;
using CoreXml.TestSupport;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Xbrl.Tests;

[TestFixture]
public sealed class XbrlFailurePathTests
{
    private const string SampleInstanceXml = """
        <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance"
                    xmlns:eg="http://example.com/xbrl">
          <xbrli:context id="c1">
            <xbrli:entity><xbrli:identifier scheme="http://example.com">001</xbrli:identifier></xbrli:entity>
            <xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period>
          </xbrli:context>
          <eg:Note id="f1" contextRef="c1">hello</eg:Note>
        </xbrli:xbrl>
        """;

    [Test]
    public void OimToJson_DuplicateFactId_CommitsZeroBytesToCallerBufferAndScrubsKey()
    {
        XbrlInstance parsed = XbrlInstanceReader.Parse(SampleInstanceXml);
        XbrlFact secretFact = parsed.Facts[0] with { Id = "SECRET_FACT_KEY_999" };
        var dupInstance = new XbrlInstance(
            parsed.SchemaRefs,
            parsed.LinkbaseRefs,
            parsed.Contexts,
            parsed.Units,
            [secretFact, secretFact],
            parsed.Footnotes,
            parsed.Namespaces);

        var output = new ArrayBufferWriter<byte>();
        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.ToJson(dupInstance, output));
        ex.FailureKind.ShouldBe(XbrlFailureKind.OimError);
        ex.Code.ShouldBe("CXML_OIM_DUP_KEY");
        ex.Message.ShouldNotContain("SECRET_FACT_KEY_999");
        ex.InnerException.ShouldBeNull();
        output.WrittenCount.ShouldBe(0);
    }

    [Test]
    public void OimToJson_FootnoteCollidingWithFactId_CommitsZeroBytesToCallerBuffer()
    {
        XbrlInstance parsed = XbrlInstanceReader.Parse(SampleInstanceXml);
        var footnotes = new Dictionary<string, XbrlFootnote>(StringComparer.Ordinal)
        {
            ["f1"] = new XbrlFootnote("f1", "en", null, "colliding footnote"),
        };
        var instance = new XbrlInstance(
            parsed.SchemaRefs,
            parsed.LinkbaseRefs,
            parsed.Contexts,
            parsed.Units,
            parsed.Facts,
            footnotes,
            parsed.Namespaces);

        var output = new ArrayBufferWriter<byte>();
        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => OimConverter.ToJson(instance, output));
        ex.FailureKind.ShouldBe(XbrlFailureKind.OimError);
        ex.Code.ShouldBe("CXML_OIM_DUP_KEY");
        output.WrittenCount.ShouldBe(0);
    }

    [Test]
    public void TaxonomyPackage_OpenFileMissingPath_ThrowsScrubbedXbrlExceptionWithoutHostPath()
    {
        string missingPath = Path.Combine(Path.GetTempPath(), $"corexml_secret_host_path_{Guid.NewGuid():N}.zip");
        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlTaxonomyPackageReader.OpenFile(missingPath));
        ex.FailureKind.ShouldBe(XbrlFailureKind.InvalidPackage);
        ex.Code.ShouldBe("CXML_XBRL_OPEN_FAILED");
        ex.InnerException.ShouldBeNull();
        ex.Message.ShouldNotContain(missingPath);
        ex.Message.ShouldNotContain("corexml_secret_host_path");
    }

    [Test]
    public void TaxonomyPackage_MalformedCatalogXml_ScrubsWireContentAndInnerException()
    {
        using var zipStream = new MemoryStream();
        using (var archive = new ZipArchive(zipStream, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteZipEntry(archive, "pkg/META-INF/taxonomyPackage.xml", """
                <tp:taxonomyPackage xmlns:tp="http://xbrl.org/2016/taxonomy-package">
                  <tp:identifier>urn:example:pkg</tp:identifier>
                  <tp:name>TestPkg</tp:name>
                </tp:taxonomyPackage>
                """);
            WriteZipEntry(archive, "pkg/META-INF/catalog.xml", """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="http://example.invalid/SECRET_CATALOG_TOKEN_123" uri="broken
                """);
        }

        zipStream.Position = 0;
        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlTaxonomyPackageReader.Open(zipStream));
        ex.FailureKind.ShouldBe(XbrlFailureKind.InvalidPackage);
        ex.Code.ShouldBe("CXML_XBRL_INVALID_CATALOG");
        ex.InnerException.ShouldBeNull();
        ex.Message.ShouldNotContain("SECRET_CATALOG_TOKEN_123");
    }

    [Test]
    public void FormulaEvaluator_DivideByZeroOrOverflow_WrapsInScrubbedXbrlException()
    {
        XbrlInstance instance = XbrlInstanceReader.Parse("""
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance"
                        xmlns:iso4217="http://www.xbrl.org/2003/iso4217"
                        xmlns:eg="http://example.com/xbrl">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="http://example.com">001</xbrli:identifier></xbrli:entity>
                <xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period>
              </xbrli:context>
              <xbrli:unit id="u1"><xbrli:measure>iso4217:USD</xbrli:measure></xbrli:unit>
              <eg:Num id="n1" contextRef="c1" unitRef="u1" decimals="0">79228162514264337593543950335</eg:Num>
              <eg:Zero id="z1" contextRef="c1" unitRef="u1" decimals="0">0</eg:Zero>
            </xbrli:xbrl>
            """);

        var divZeroAssertion = new XbrlFormulaAssertion(
            Id: "SECRET_FORMULA_ID_42",
            Kind: XbrlAssertionKind.Value,
            TestExpression: "($a div $b) eq 0",
            Message: "div by zero",
            FactVariables: new Dictionary<string, XmlExpandedName>(StringComparer.Ordinal)
            {
                ["a"] = new XmlExpandedName("Num", "http://example.com/xbrl"),
                ["b"] = new XmlExpandedName("Zero", "http://example.com/xbrl"),
            });

        XbrlException divEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            XbrlFormulaEvaluator.Evaluate(instance, [divZeroAssertion]));
        divEx.FailureKind.ShouldBe(XbrlFailureKind.FormulaError);
        divEx.Code.ShouldBe("CXML_XBRL_FORMULA_EVAL");
        divEx.InnerException.ShouldBeNull();
        divEx.Message.ShouldNotContain("SECRET_FORMULA_ID_42");

        // Consistency assertion decimal subtraction overflow: computed (7.5e28) - reported (-5e27) = 8.0e28 > decimal.MaxValue
        XbrlInstance overflowInstance = XbrlInstanceReader.Parse("""
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance"
                        xmlns:iso4217="http://www.xbrl.org/2003/iso4217"
                        xmlns:eg="http://example.com/xbrl">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="http://example.com">001</xbrli:identifier></xbrli:entity>
                <xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period>
              </xbrli:context>
              <xbrli:unit id="u1"><xbrli:measure>iso4217:USD</xbrli:measure></xbrli:unit>
              <eg:Target id="t1" contextRef="c1" unitRef="u1" decimals="0">-5000000000000000000000000000</eg:Target>
              <eg:Val id="v1" contextRef="c1" unitRef="u1" decimals="0">5000000000000000000000000000</eg:Val>
            </xbrli:xbrl>
            """);

        var consistencyAssertion = new XbrlFormulaAssertion(
            Id: "CONSISTENCY_OVERFLOW",
            Kind: XbrlAssertionKind.Consistency,
            TestExpression: "$v * 15",
            Message: "overflow",
            FactVariables: new Dictionary<string, XmlExpandedName>(StringComparer.Ordinal)
            {
                ["v"] = new XmlExpandedName("Val", "http://example.com/xbrl"),
            },
            ConsistencyTargetConcept: new XmlExpandedName("Target", "http://example.com/xbrl"));

        XbrlException ovfEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            XbrlFormulaEvaluator.Evaluate(overflowInstance, [consistencyAssertion]));
        ovfEx.FailureKind.ShouldBe(XbrlFailureKind.FormulaError);
        ovfEx.Code.ShouldBe("CXML_XBRL_FORMULA_EVAL");
        ovfEx.InnerException.ShouldBeNull();
    }

    [Test]
    public void TableRenderer_OversizedRowColumnProduct_ThrowsLimitExceededWithoutOverflow()
    {
        XbrlInstance instance = XbrlInstanceReader.Parse(SampleInstanceXml);
        var rows = new XbrlTableRuleNode[4_000];
        var cols = new XbrlTableRuleNode[4_000];
        var dummy = new XbrlTableRuleNode("n", "N");
        Array.Fill(rows, dummy);
        Array.Fill(cols, dummy);

        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            XbrlTableRenderer.Render("t1", instance, rows, cols));
        ex.FailureKind.ShouldBe(XbrlFailureKind.LimitExceeded);
        ex.Code.ShouldBe("CXML_XBRL_TABLE_TOO_LARGE");
        ex.InnerException.ShouldBeNull();
    }

    [Test]
    public void DtsLoader_InvalidXsdCompilation_WrapsXmlSchemaExceptionInScrubbedXbrlException()
    {
        byte[] badSchema = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:test:bad">
              <xs:element name="Broken" type="xs:nonExistentType_SECRET_777"/>
            </xs:schema>
            """u8.ToArray();

        XmlCatalog catalog = XmlCatalog.Parse("""
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="urn:test:bad.xsd" uri="bad.xsd"/>
            </catalog>
            """u8);

        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            XbrlDtsLoader.LoadFromCatalog(
                catalog,
                key => key.EndsWith("bad.xsd", StringComparison.Ordinal) ? badSchema : null,
                ["urn:test:bad.xsd"],
                compileXsd: true));
        ex.FailureKind.ShouldBe(XbrlFailureKind.InvalidTaxonomy);
        ex.Code.ShouldBe("CXML_XBRL_SCHEMA_ERROR");
        ex.InnerException.ShouldBeNull();
        ex.Message.ShouldNotContain("SECRET_777");
    }

    [Test]
    public void StringEntryPointsAndCsvMetadata_PreQuotaCheckedAndScrubbed()
    {
        var tinyLimits = new XbrlLimits { MaxDocumentBytes = 32 };
        string big = new('a', 100);

        XbrlException instEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            XbrlInstanceReader.Parse(big, tinyLimits));
        instEx.FailureKind.ShouldBe(XbrlFailureKind.LimitExceeded);
        instEx.InnerException.ShouldBeNull();

        XbrlException ixEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            InlineXbrlExtractor.Extract(big, tinyLimits));
        ixEx.FailureKind.ShouldBe(XbrlFailureKind.LimitExceeded);
        ixEx.InnerException.ShouldBeNull();

        XbrlException jsonEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            OimConverter.FromJson(big, tinyLimits));
        jsonEx.FailureKind.ShouldBe(XbrlFailureKind.LimitExceeded);
        jsonEx.InnerException.ShouldBeNull();

        var oversizedMetaPkg = new XbrlCsvPackage(
            new byte[64],
            new Dictionary<string, byte[]>(StringComparer.Ordinal));
        XbrlException csvMetaEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            OimConverter.FromCsv(oversizedMetaPkg, tinyLimits));
        csvMetaEx.FailureKind.ShouldBe(XbrlFailureKind.LimitExceeded);
        csvMetaEx.Code.ShouldBe("CXML_OIM_TOO_LARGE");

        // Verify wire value scrubbing on malformed numeric fact
        string badDecimalXml = """
            <xbrli:xbrl xmlns:xbrli="http://www.xbrl.org/2003/instance"
                        xmlns:iso4217="http://www.xbrl.org/2003/iso4217"
                        xmlns:eg="http://example.com/xbrl">
              <xbrli:context id="c1">
                <xbrli:entity><xbrli:identifier scheme="http://example.com">001</xbrli:identifier></xbrli:entity>
                <xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period>
              </xbrli:context>
              <xbrli:unit id="u1"><xbrli:measure>iso4217:USD</xbrli:measure></xbrli:unit>
              <eg:Num id="n1" contextRef="c1" unitRef="u1" decimals="0">SECRET_TIN_999887777</eg:Num>
            </xbrli:xbrl>
            """;
        XbrlException decEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            XbrlInstanceReader.Parse(badDecimalXml));
        decEx.FailureKind.ShouldBe(XbrlFailureKind.InvalidFormat);
        decEx.Message.ShouldNotContain("SECRET_TIN_999887777");
        decEx.InnerException.ShouldBeNull();
    }

    [Test]
    public void InlineXbrl_EscapedNonNumericWriterDepthExceeded_WrapsInScrubbedXbrlException()
    {
        // Parse with MaxDepth = 8, then extract with MaxDepth = 2 so nested inner markup in escape="true" triggers
        // Utf8XmlWriter MaxDepthExceeded (a non-MaxSizeExceeded XmlProcessingException).
        const string ixbrl = """
            <html xmlns="http://www.w3.org/1999/xhtml"
                  xmlns:ix="http://www.xbrl.org/2013/inlineXBRL"
                  xmlns:xbrli="http://www.xbrl.org/2003/instance"
                  xmlns:eg="http://example.com/xbrl"
                  xml:lang="en">
              <head>
                <ix:header>
                  <ix:resources>
                    <xbrli:context id="c1">
                      <xbrli:entity><xbrli:identifier scheme="http://example.com">001</xbrli:identifier></xbrli:entity>
                      <xbrli:period><xbrli:instant>2025-12-31</xbrli:instant></xbrli:period>
                    </xbrli:context>
                  </ix:resources>
                </ix:header>
              </head>
              <body>
                <ix:nonNumeric name="eg:Disclosure" contextRef="c1" escape="true">
                  <div><div><div><span>SECRET_DISCLOSURE_TEXT</span></div></div></div>
                </ix:nonNumeric>
              </body>
            </html>
            """;

        using CoreXml.Dom.XmlDocument doc = CoreXml.Dom.XmlDocument.Parse(ixbrl);
        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            InlineXbrlExtractor.Extract(doc, new XbrlLimits { MaxDepth = 2 }));
        ex.FailureKind.ShouldBe(XbrlFailureKind.InvalidXml);
        ex.Code.ShouldBe("CXML_XBRL_INVALID_XML");
        ex.InnerException.ShouldBeNull();
        ex.Message.ShouldNotContain("SECRET_DISCLOSURE_TEXT");
    }

    private static void WriteZipEntry(ZipArchive archive, string path, string content)
    {
        ZipArchiveEntry entry = archive.CreateEntry(path);
        using Stream s = entry.Open();
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        s.Write(bytes, 0, bytes.Length);
    }
}
