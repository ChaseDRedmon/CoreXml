using System.IO.Compression;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Catalogs;
using System.Text.Xml.Linking;
using System.Text.Xml.Xbrl;
using Xunit;

namespace SystemTextXml.Xbrl.Tests;

public sealed class XbrlTaxonomyAndDtsTests
{
    private const string TaxNs = "urn:stx:test:tax";

    private const string ValidMetadataXml = """
        <tp:taxonomyPackage xmlns:tp="http://xbrl.org/2016/taxonomy-package" xml:lang="en">
          <tp:identifier>urn:stx:tax:demo:2025</tp:identifier>
          <tp:name>Synthetic Demo Taxonomy</tp:name>
          <tp:version>1.0</tp:version>
          <tp:publisher>Synthetic Corp</tp:publisher>
          <tp:entryPoints>
            <tp:entryPoint>
              <tp:name>Demo Entry Point</tp:name>
              <tp:entryPointDocument href="http://example.invalid/tax/2025/entry.xsd"/>
              <tp:languages><tp:language>en</tp:language></tp:languages>
            </tp:entryPoint>
          </tp:entryPoints>
        </tp:taxonomyPackage>
        """;

    private const string ValidCatalogXml = """
        <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
          <rewriteURI uriStartString="http://example.invalid/tax/2025/" rewritePrefix="../tax/"/>
        </catalog>
        """;

    private const string CoreXsd = """
        <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                   xmlns:xbrli="http://www.xbrl.org/2003/instance"
                   xmlns:link="http://www.xbrl.org/2003/linkbase"
                   xmlns:xlink="http://www.w3.org/1999/xlink"
                   targetNamespace="urn:stx:test:tax"
                   elementFormDefault="qualified">
          <xs:annotation>
            <xs:appinfo>
              <link:linkbaseRef xlink:type="simple" xlink:href="def-base.xml"
                                xlink:role="http://www.xbrl.org/2003/role/definitionLinkbaseRef"
                                xlink:arcrole="http://www.w3.org/1999/xlink/properties/linkbase"/>
              <link:linkbaseRef xlink:type="simple" xlink:href="def-override.xml"
                                xlink:role="http://www.xbrl.org/2003/role/definitionLinkbaseRef"
                                xlink:arcrole="http://www.w3.org/1999/xlink/properties/linkbase"/>
            </xs:appinfo>
          </xs:annotation>
          <xs:element name="Revenue" id="tax_Revenue" type="xbrli:monetaryItemType" xbrli:periodType="duration" xbrli:balance="credit"/>
          <xs:element name="GeoTable" id="tax_GeoTable" abstract="true"/>
          <xs:element name="GeoAxis" id="tax_GeoAxis" abstract="true"/>
          <xs:element name="GeoDomain" id="tax_GeoDomain" abstract="true"/>
          <xs:element name="EMEA" id="tax_EMEA" abstract="true"/>
          <xs:element name="APAC" id="tax_APAC" abstract="true"/>
        </xs:schema>
        """;

    private const string DefBaseXml = """
        <link:linkbase xmlns:link="http://www.xbrl.org/2003/linkbase"
                       xmlns:xlink="http://www.w3.org/1999/xlink"
                       xmlns:xbrldt="http://xbrl.org/2005/xbrldt">
          <link:definitionLink xlink:type="extended" xlink:role="http://www.xbrl.org/2003/role/link">
            <link:loc xlink:type="locator" xlink:href="entry.xsd#tax_Revenue" xlink:label="rev"/>
            <link:loc xlink:type="locator" xlink:href="entry.xsd#tax_GeoTable" xlink:label="tbl"/>
            <link:loc xlink:type="locator" xlink:href="entry.xsd#tax_GeoAxis" xlink:label="axis"/>
            <link:loc xlink:type="locator" xlink:href="entry.xsd#tax_GeoDomain" xlink:label="dom"/>
            <link:loc xlink:type="locator" xlink:href="entry.xsd#tax_EMEA" xlink:label="emea"/>
            <link:loc xlink:type="locator" xlink:href="entry.xsd#tax_APAC" xlink:label="apac"/>
            <link:definitionArc xlink:type="arc" xlink:arcrole="http://xbrl.org/int/dim/arcrole/all" xlink:from="rev" xlink:to="tbl" xbrldt:contextElement="segment" xbrldt:closed="true" priority="1"/>
            <link:definitionArc xlink:type="arc" xlink:arcrole="http://xbrl.org/int/dim/arcrole/hypercube-dimension" xlink:from="tbl" xlink:to="axis" priority="1"/>
            <link:definitionArc xlink:type="arc" xlink:arcrole="http://xbrl.org/int/dim/arcrole/dimension-domain" xlink:from="axis" xlink:to="dom" priority="1"/>
            <link:definitionArc xlink:type="arc" xlink:arcrole="http://xbrl.org/int/dim/arcrole/domain-member" xlink:from="dom" xlink:to="emea" priority="1"/>
            <link:definitionArc xlink:type="arc" xlink:arcrole="http://xbrl.org/int/dim/arcrole/domain-member" xlink:from="dom" xlink:to="apac" priority="1"/>
          </link:definitionLink>
        </link:linkbase>
        """;

    private const string DefOverrideXml = """
        <link:linkbase xmlns:link="http://www.xbrl.org/2003/linkbase"
                       xmlns:xlink="http://www.w3.org/1999/xlink">
          <link:definitionLink xlink:type="extended" xlink:role="http://www.xbrl.org/2003/role/link">
            <link:loc xlink:type="locator" xlink:href="entry.xsd#tax_GeoDomain" xlink:label="dom"/>
            <link:loc xlink:type="locator" xlink:href="entry.xsd#tax_APAC" xlink:label="apac"/>
            <link:definitionArc xlink:type="arc" xlink:arcrole="http://xbrl.org/int/dim/arcrole/domain-member" xlink:from="dom" xlink:to="apac" priority="5" use="prohibited"/>
          </link:definitionLink>
        </link:linkbase>
        """;

    internal static MemoryStream CreateZipPackage(Action<ZipArchive> populate)
    {
        var ms = new MemoryStream();
        using (var archive = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            populate(archive);
        }
        ms.Position = 0;
        return ms;
    }

    internal static void AddTextEntry(ZipArchive archive, string name, string content, uint? externalAttributes = null, CompressionLevel level = CompressionLevel.Fastest)
    {
        ZipArchiveEntry entry = archive.CreateEntry(name, level);
        if (externalAttributes is { } attr)
            entry.ExternalAttributes = unchecked((int)attr);
        using Stream s = entry.Open();
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        s.Write(bytes);
    }

    [Fact]
    public void TaxonomyPackage_ValidZip_LoadsDtsAndResolvesCrossLinkbaseArcProhibition()
    {
        using MemoryStream zipStream = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", ValidMetadataXml);
            AddTextEntry(z, "demo-pkg/META-INF/catalog.xml", ValidCatalogXml);
            AddTextEntry(z, "demo-pkg/tax/entry.xsd", CoreXsd);
            AddTextEntry(z, "demo-pkg/tax/def-base.xml", DefBaseXml);
            AddTextEntry(z, "demo-pkg/tax/def-override.xml", DefOverrideXml);
        });

        using XbrlTaxonomyPackageReader pkg = XbrlTaxonomyPackageReader.Open(zipStream);
        Assert.Equal("demo-pkg", pkg.PackageRoot);
        Assert.Equal("urn:stx:tax:demo:2025", pkg.Metadata.Identifier);
        Assert.Single(pkg.Metadata.EntryPoints);

        XbrlDts dts = XbrlDtsLoader.LoadFromPackage(pkg);
        Assert.Equal(3, dts.LoadedDocuments.Count);
        Assert.NotNull(dts.GetConcept(new XmlExpandedName("Revenue", TaxNs)));

        IReadOnlyList<XLinkArc> domainMembers = dts.GetEffectiveArcs(XbrlNamespaces.ArcRoleDomainMember);
        Assert.Single(domainMembers);
        Assert.Equal("emea", domainMembers[0].To);
    }

    [Fact]
    public void TaxonomyPackage_ZipSlip_Rejected()
    {
        using MemoryStream zipStream = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", ValidMetadataXml);
            AddTextEntry(z, "demo-pkg/../evil.xsd", "<xs:schema/>");
        });

        XbrlException ex = Assert.Throws<XbrlException>(() => XbrlTaxonomyPackageReader.Open(zipStream));
        Assert.Equal(XbrlFailureKind.PathViolation, ex.FailureKind);
    }

    [Fact]
    public void TaxonomyPackage_DuplicateEntry_And_CaseCollision_Rejected()
    {
        using MemoryStream dupZip = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", ValidMetadataXml);
            AddTextEntry(z, "demo-pkg/tax/a.xsd", CoreXsd);
            AddTextEntry(z, "demo-pkg/tax/a.xsd", CoreXsd);
        });
        XbrlException dupEx = Assert.Throws<XbrlException>(() => XbrlTaxonomyPackageReader.Open(dupZip));
        Assert.Equal(XbrlFailureKind.DuplicateDefinition, dupEx.FailureKind);

        using MemoryStream caseZip = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", ValidMetadataXml);
            AddTextEntry(z, "demo-pkg/tax/A.xsd", CoreXsd);
            AddTextEntry(z, "demo-pkg/tax/a.xsd", CoreXsd);
        });
        XbrlException caseEx = Assert.Throws<XbrlException>(() => XbrlTaxonomyPackageReader.Open(caseZip));
        Assert.Equal(XbrlFailureKind.DuplicateDefinition, caseEx.FailureKind);
    }

    [Fact]
    public void TaxonomyPackage_SymlinkEntry_Rejected()
    {
        using MemoryStream zipStream = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", ValidMetadataXml);
            AddTextEntry(z, "demo-pkg/tax/link.xsd", "/etc/passwd", externalAttributes: 0xA1FF_0000u);
        });

        XbrlException ex = Assert.Throws<XbrlException>(() => XbrlTaxonomyPackageReader.Open(zipStream));
        Assert.Equal(XbrlFailureKind.PathViolation, ex.FailureKind);
    }

    [Fact]
    public void TaxonomyPackage_CompressionBomb_Rejected()
    {
        string repeated = new('A', 200_000);
        using MemoryStream zipStream = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", ValidMetadataXml);
            AddTextEntry(z, "demo-pkg/tax/bomb.txt", repeated, level: CompressionLevel.SmallestSize);
        });

        var limits = new XbrlLimits { MaxCompressionRatio = 10.0 };
        using XbrlTaxonomyPackageReader pkg = XbrlTaxonomyPackageReader.Open(zipStream, limits);
        XbrlException ex = Assert.Throws<XbrlException>(() => pkg.ReadEntryBytes("demo-pkg/tax/bomb.txt"));
        Assert.Equal(XbrlFailureKind.LimitExceeded, ex.FailureKind);
    }

    [Fact]
    public void TaxonomyPackage_DuplicatePolicyElement_Rejected()
    {
        const string dupMeta = """
            <tp:taxonomyPackage xmlns:tp="http://xbrl.org/2016/taxonomy-package">
              <tp:identifier>urn:first</tp:identifier>
              <tp:identifier>urn:second</tp:identifier>
              <tp:name>Dup</tp:name>
            </tp:taxonomyPackage>
            """;

        using MemoryStream zipStream = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", dupMeta);
        });

        XbrlException ex = Assert.Throws<XbrlException>(() => XbrlTaxonomyPackageReader.Open(zipStream));
        Assert.Equal(XbrlFailureKind.DuplicateDefinition, ex.FailureKind);
    }

    [Fact]
    public void TaxonomyPackage_DanglingSymlinkFile_Rejected()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "stx-xbrl-sym-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        string linkPath = Path.Combine(tmpDir, "dangling.zip");
        try
        {
            File.CreateSymbolicLink(linkPath, Path.Combine(tmpDir, "nonexistent.zip"));
            XbrlException ex = Assert.Throws<XbrlException>(() => XbrlTaxonomyPackageReader.OpenFile(linkPath));
            Assert.Equal(XbrlFailureKind.PathViolation, ex.FailureKind);
        }
        finally
        {
            if (Directory.Exists(tmpDir))
                Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void DtsLoader_UnmappedRemoteImport_And_LinkbaseRef_RefusedWithZeroNetworkIo()
    {
        const string remoteImportXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:stx:test">
              <xs:import namespace="urn:remote" schemaLocation="https://127.0.0.1:9/never.xsd"/>
            </xs:schema>
            """;
        const string remoteLbXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                       xmlns:link="http://www.xbrl.org/2003/linkbase"
                       xmlns:xlink="http://www.w3.org/1999/xlink"
                       targetNamespace="urn:stx:test">
              <xs:annotation><xs:appinfo>
                <link:linkbaseRef xlink:type="simple" xlink:href="https://evil.invalid/lb.xml"/>
              </xs:appinfo></xs:annotation>
            </xs:schema>
            """;

        XmlCatalog entryCatalog = XmlCatalog.Parse("""
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/tax/entry.xsd" uri="entry.xsd"/>
            </catalog>
            """);
        XbrlException ex1 = Assert.Throws<XbrlException>(() =>
            XbrlDtsLoader.LoadFromCatalog(
                entryCatalog,
                k => string.Equals(k, "entry.xsd", StringComparison.Ordinal) ? Encoding.UTF8.GetBytes(remoteImportXsd) : null,
                ["http://example.invalid/tax/entry.xsd"]));
        Assert.Equal(XbrlFailureKind.RemoteReferenceProhibited, ex1.FailureKind);

        XbrlException ex2 = Assert.Throws<XbrlException>(() =>
            XbrlDtsLoader.LoadFromCatalog(
                entryCatalog,
                k => string.Equals(k, "entry.xsd", StringComparison.Ordinal) ? Encoding.UTF8.GetBytes(remoteLbXsd) : null,
                ["http://example.invalid/tax/entry.xsd"]));
        Assert.Equal(XbrlFailureKind.RemoteReferenceProhibited, ex2.FailureKind);

        // Unmapped remote entry point URI itself is also rejected with zero network I/O.
        XbrlException ex3 = Assert.Throws<XbrlException>(() =>
            XbrlDtsLoader.LoadFromCatalog(
                XmlCatalog.Empty,
                static _ => null,
                ["https://127.0.0.1:9/entry.xsd"]));
        Assert.Equal(XbrlFailureKind.RemoteReferenceProhibited, ex3.FailureKind);
    }

    [Fact]
    public void TaxonomyPackage_DtdInMetadata_Rejected()
    {
        const string dtdMeta = """
            <!DOCTYPE taxonomyPackage [ <!ENTITY xxe "boom"> ]>
            <tp:taxonomyPackage xmlns:tp="http://xbrl.org/2016/taxonomy-package">
              <tp:identifier>&xxe;</tp:identifier>
              <tp:name>Bad</tp:name>
            </tp:taxonomyPackage>
            """;

        using MemoryStream zipStream = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", dtdMeta);
        });

        XbrlException ex = Assert.Throws<XbrlException>(() => XbrlTaxonomyPackageReader.Open(zipStream));
        Assert.Equal(XbrlFailureKind.DtdProhibited, ex.FailureKind);
    }
}
