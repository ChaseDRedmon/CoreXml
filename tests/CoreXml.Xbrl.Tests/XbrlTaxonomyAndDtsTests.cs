using System.IO.Compression;
using System.Text;
using CoreXml;
using CoreXml.Catalogs;
using CoreXml.Linking;
using CoreXml.Xbrl;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Xbrl.Tests;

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

    [Test]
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
        pkg.PackageRoot.ShouldBe("demo-pkg");
        pkg.Metadata.Identifier.ShouldBe("urn:stx:tax:demo:2025");
        pkg.Metadata.EntryPoints.ShouldHaveSingleItem();

        XbrlDts dts = XbrlDtsLoader.LoadFromPackage(pkg);
        dts.LoadedDocuments.Count.ShouldBe(3);
        dts.GetConcept(new XmlExpandedName("Revenue", TaxNs)).ShouldNotBeNull();

        IReadOnlyList<XLinkArc> domainMembers = dts.GetEffectiveArcs(XbrlNamespaces.ArcRoleDomainMember);
        domainMembers.ShouldHaveSingleItem();
        domainMembers[0].To.ShouldBe("emea");

        // Regression (#1): XdtSchema.FromDts MUST consume dts.EffectiveDefinitionArcs so cross-linkbase prohibition removes APAC.
        XdtSchema xdt = XdtSchema.FromDts(dts);
        var geoAxis = new XmlExpandedName("GeoAxis", TaxNs);
        var emea = new XmlExpandedName("EMEA", TaxNs);
        var apac = new XmlExpandedName("APAC", TaxNs);
        xdt.Dimensions.ContainsKey(geoAxis).ShouldBeTrue();
        (xdt.Dimensions[geoAxis].AllowedMembers!).ShouldContain(emea);
        (xdt.Dimensions[geoAxis].AllowedMembers!).ShouldNotContain(apac);
    }

    [Test]
    public void XdtFromDts_CapturesTypedDomainRef_And_AppliesDefaultWithoutDomainArc()
    {
        const string typedXsd = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                       xmlns:xbrldt="http://xbrl.org/2005/xbrldt"
                       xmlns:link="http://www.xbrl.org/2003/linkbase"
                       xmlns:xlink="http://www.w3.org/1999/xlink"
                       targetNamespace="urn:stx:test:tax" elementFormDefault="qualified">
              <xs:annotation><xs:appinfo>
                <link:linkbaseRef xlink:type="simple" xlink:href="def.xml"/>
              </xs:appinfo></xs:annotation>
              <xs:element name="TypedAxis" id="t_axis" abstract="true" xbrldt:typedDomainRef="#t_dom"/>
              <xs:element name="TypedDomain" id="t_dom" type="xs:string"/>
              <xs:element name="SimpleAxis" id="s_axis" abstract="true"/>
              <xs:element name="DefMem" id="s_def" abstract="true"/>
            </xs:schema>
            """;
        const string typedDef = """
            <link:linkbase xmlns:link="http://www.xbrl.org/2003/linkbase" xmlns:xlink="http://www.w3.org/1999/xlink">
              <link:definitionLink xlink:type="extended" xlink:role="http://www.xbrl.org/2003/role/link">
                <link:loc xlink:type="locator" xlink:href="entry.xsd#s_axis" xlink:label="ax"/>
                <link:loc xlink:type="locator" xlink:href="entry.xsd#s_def" xlink:label="df"/>
                <link:definitionArc xlink:type="arc" xlink:arcrole="http://xbrl.org/int/dim/arcrole/dimension-default" xlink:from="ax" xlink:to="df"/>
              </link:definitionLink>
            </link:linkbase>
            """;

        using MemoryStream zipStream = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", ValidMetadataXml);
            AddTextEntry(z, "demo-pkg/META-INF/catalog.xml", ValidCatalogXml);
            AddTextEntry(z, "demo-pkg/tax/entry.xsd", typedXsd);
            AddTextEntry(z, "demo-pkg/tax/def.xml", typedDef);
        });

        using XbrlTaxonomyPackageReader pkg = XbrlTaxonomyPackageReader.Open(zipStream);
        XbrlDts dts = XbrlDtsLoader.LoadFromPackage(pkg);
        XdtSchema xdt = XdtSchema.FromDts(dts);

        var typedAxis = new XmlExpandedName("TypedAxis", TaxNs);
        var simpleAxis = new XmlExpandedName("SimpleAxis", TaxNs);
        xdt.Dimensions[typedAxis].IsTyped.ShouldBeTrue();
        xdt.Dimensions[typedAxis].TypedDomainElement.ShouldBe(new XmlExpandedName("TypedDomain", TaxNs));
        xdt.Dimensions[simpleAxis].DefaultMember.ShouldBe(new XmlExpandedName("DefMem", TaxNs));
    }

    [Test]
    public void TaxonomyPackage_CatalogExactUri_NoTrailingSlashRewrite_And_GroupBase()
    {
        const string catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/exact/a.xsd" uri="../tax/a.xsd"/>
              <group xml:base="../tax/">
                <rewriteURI uriStartString="http://example.invalid/notrail" rewritePrefix="."/>
              </group>
            </catalog>
            """;

        using MemoryStream zipStream = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", ValidMetadataXml);
            AddTextEntry(z, "demo-pkg/META-INF/catalog.xml", catalogXml);
            AddTextEntry(z, "demo-pkg/tax/a.xsd", CoreXsd);
            AddTextEntry(z, "demo-pkg/tax/entry.xsd", CoreXsd);
        });

        using XbrlTaxonomyPackageReader pkg = XbrlTaxonomyPackageReader.Open(zipStream);
        // Exact <uri> matches exact key only, never a.xsd.extra.
        pkg.TryResolveResource("http://example.invalid/exact/a.xsd", out string resolvedA, out _).ShouldBeTrue();
        resolvedA.ShouldBe("demo-pkg/tax/a.xsd");
        pkg.TryResolveResource("http://example.invalid/exact/a.xsd.extra", out _, out _).ShouldBeFalse();

        // No-trailing-slash <rewriteURI> resolves leading slash cleanly and exact prefix returns false cleanly.
        pkg.TryResolveResource("http://example.invalid/notrail/entry.xsd", out string resolvedEntry, out _).ShouldBeTrue();
        resolvedEntry.ShouldBe("demo-pkg/tax/entry.xsd");
        pkg.TryResolveResource("http://example.invalid/notrail", out _, out _).ShouldBeFalse();

        // Virtual catalog resolver returns NotMapped (never throws) on unmapped remote key.
        CatalogRestrictedResolver resolver = pkg.CreateCatalogResolver();
        resolver.ResolveUriBytes("https://evil.invalid/x.xsd", out _, out _).ShouldNotBe(CatalogResolutionStatus.Resolved);
    }

    [Test]
    public void TaxonomyPackage_DuplicateLanguages_And_LexicalSymlinkDotDot_Rejected()
    {
        const string dupLangMeta = """
            <tp:taxonomyPackage xmlns:tp="http://xbrl.org/2016/taxonomy-package">
              <tp:identifier>urn:dup</tp:identifier>
              <tp:name>Dup</tp:name>
              <tp:entryPoints><tp:entryPoint><tp:name>EP</tp:name>
                <tp:languages><tp:language>en</tp:language></tp:languages>
                <tp:languages><tp:language>de</tp:language></tp:languages>
              </tp:entryPoint></tp:entryPoints>
            </tp:taxonomyPackage>
            """;

        using MemoryStream zipStream = CreateZipPackage(z => AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", dupLangMeta));
        ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlTaxonomyPackageReader.Open(zipStream)).FailureKind.ShouldBe(XbrlFailureKind.DuplicateDefinition);

        string tmpDir = Path.Combine(Path.GetTempPath(), "stx-xbrl-symdir-" + Guid.NewGuid().ToString("N"));
        string realDir = Path.Combine(tmpDir, "real");
        string symDir = Path.Combine(tmpDir, "symdir");
        Directory.CreateDirectory(realDir);
        string realZip = Path.Combine(tmpDir, "pkg.zip");
        File.WriteAllBytes(realZip, []);
        try
        {
            Directory.CreateSymbolicLink(symDir, realDir);
            string trickyPath = Path.Combine(symDir, "..", "pkg.zip");
            ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlTaxonomyPackageReader.OpenFile(trickyPath)).FailureKind.ShouldBe(XbrlFailureKind.PathViolation);
        }
        finally
        {
            if (Directory.Exists(tmpDir))
                Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Test]
    public void TaxonomyPackage_ZipSlip_Rejected()
    {
        using MemoryStream zipStream = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", ValidMetadataXml);
            AddTextEntry(z, "demo-pkg/../evil.xsd", "<xs:schema/>");
        });

        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlTaxonomyPackageReader.Open(zipStream));
        ex.FailureKind.ShouldBe(XbrlFailureKind.PathViolation);
    }

    [Test]
    public void TaxonomyPackage_DuplicateEntry_And_CaseCollision_Rejected()
    {
        using MemoryStream dupZip = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", ValidMetadataXml);
            AddTextEntry(z, "demo-pkg/tax/a.xsd", CoreXsd);
            AddTextEntry(z, "demo-pkg/tax/a.xsd", CoreXsd);
        });
        XbrlException dupEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlTaxonomyPackageReader.Open(dupZip));
        dupEx.FailureKind.ShouldBe(XbrlFailureKind.DuplicateDefinition);

        using MemoryStream caseZip = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", ValidMetadataXml);
            AddTextEntry(z, "demo-pkg/tax/A.xsd", CoreXsd);
            AddTextEntry(z, "demo-pkg/tax/a.xsd", CoreXsd);
        });
        XbrlException caseEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlTaxonomyPackageReader.Open(caseZip));
        caseEx.FailureKind.ShouldBe(XbrlFailureKind.DuplicateDefinition);
    }

    [Test]
    public void TaxonomyPackage_SymlinkEntry_Rejected()
    {
        using MemoryStream zipStream = CreateZipPackage(z =>
        {
            AddTextEntry(z, "demo-pkg/META-INF/taxonomyPackage.xml", ValidMetadataXml);
            AddTextEntry(z, "demo-pkg/tax/link.xsd", "/etc/passwd", externalAttributes: 0xA1FF_0000u);
        });

        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlTaxonomyPackageReader.Open(zipStream));
        ex.FailureKind.ShouldBe(XbrlFailureKind.PathViolation);
    }

    [Test]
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
        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => pkg.ReadEntryBytes("demo-pkg/tax/bomb.txt"));
        ex.FailureKind.ShouldBe(XbrlFailureKind.LimitExceeded);
    }

    [Test]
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

        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlTaxonomyPackageReader.Open(zipStream));
        ex.FailureKind.ShouldBe(XbrlFailureKind.DuplicateDefinition);
    }

    [Test]
    public void TaxonomyPackage_DanglingSymlinkFile_Rejected()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), "stx-xbrl-sym-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        string linkPath = Path.Combine(tmpDir, "dangling.zip");
        try
        {
            File.CreateSymbolicLink(linkPath, Path.Combine(tmpDir, "nonexistent.zip"));
            XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlTaxonomyPackageReader.OpenFile(linkPath));
            ex.FailureKind.ShouldBe(XbrlFailureKind.PathViolation);
        }
        finally
        {
            if (Directory.Exists(tmpDir))
                Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Test]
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
        XbrlException ex1 = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            XbrlDtsLoader.LoadFromCatalog(
                entryCatalog,
                k => string.Equals(k, "entry.xsd", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)Encoding.UTF8.GetBytes(remoteImportXsd) : null,
                ["http://example.invalid/tax/entry.xsd"]));
        ex1.FailureKind.ShouldBe(XbrlFailureKind.RemoteReferenceProhibited);

        XbrlException ex2 = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            XbrlDtsLoader.LoadFromCatalog(
                entryCatalog,
                k => string.Equals(k, "entry.xsd", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)Encoding.UTF8.GetBytes(remoteLbXsd) : null,
                ["http://example.invalid/tax/entry.xsd"]));
        ex2.FailureKind.ShouldBe(XbrlFailureKind.RemoteReferenceProhibited);

        // Unmapped remote entry point URI itself is also rejected with zero network I/O.
        XbrlException ex3 = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            XbrlDtsLoader.LoadFromCatalog(
                XmlCatalog.Empty,
                static _ => null,
                ["https://127.0.0.1:9/entry.xsd"]));
        ex3.FailureKind.ShouldBe(XbrlFailureKind.RemoteReferenceProhibited);
    }

    [Test]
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

        XbrlException ex = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() => XbrlTaxonomyPackageReader.Open(zipStream));
        ex.FailureKind.ShouldBe(XbrlFailureKind.DtdProhibited);
    }

    [Test]
    public void DtsLoader_MappedNotFound_FailsClosed_WithoutSystemOrDirectFallback()
    {
        const string validSchema = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:stx:test:ok"/>
            """;
        const string entryImportingRaw = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:stx:test:entry">
              <xs:import namespace="urn:stx:test:raw" schemaLocation="sub/missing-raw.xsd"/>
            </xs:schema>
            """;
        const string entryImportingCombined = """
            <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:stx:test:entry">
              <xs:import namespace="urn:stx:test:comb" schemaLocation="missing-comb.xsd"/>
            </xs:schema>
            """;

        XmlCatalog catalog = XmlCatalog.Parse("""
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="https://example.invalid/tax/broken-entry.xsd" uri="tax/missing-entry.xsd"/>
              <system systemId="https://example.invalid/tax/broken-entry.xsd" uri="tax/fallback-entry.xsd"/>
              <system systemId="https://example.invalid/tax/sys-only.xsd" uri="tax/fallback-entry.xsd"/>
              <uri name="http://example.invalid/tax/raw-import-entry.xsd" uri="tax/raw-import-entry.xsd"/>
              <uri name="sub/missing-raw.xsd" uri="tax/nonexistent-raw.xsd"/>
              <system systemId="sub/missing-raw.xsd" uri="tax/fallback-entry.xsd"/>
              <uri name="http://example.invalid/tax/comb-import-entry.xsd" uri="tax/comb-import-entry.xsd"/>
              <uri name="tax/missing-comb.xsd" uri="tax/nonexistent-comb.xsd"/>
              <system systemId="tax/missing-comb.xsd" uri="tax/fallback-entry.xsd"/>
            </catalog>
            """);

        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal)
        {
            ["tax/fallback-entry.xsd"] = Encoding.UTF8.GetBytes(validSchema),
            ["tax/raw-import-entry.xsd"] = Encoding.UTF8.GetBytes(entryImportingRaw),
            ["tax/sub/missing-raw.xsd"] = Encoding.UTF8.GetBytes(validSchema),
            ["tax/comb-import-entry.xsd"] = Encoding.UTF8.GetBytes(entryImportingCombined),
            ["tax/missing-comb.xsd"] = Encoding.UTF8.GetBytes(validSchema),
        };

        var requestedKeys = new List<string>();
        ReadOnlyMemory<byte>? Provider(string key)
        {
            requestedKeys.Add(key);
            return files.TryGetValue(key, out byte[]? b) ? (ReadOnlyMemory<byte>?)b : null;
        }

        // 1. MappedNotFound on remote entry URI fails closed with CXML_XBRL_REF_NOT_FOUND without falling back to <system>.
        requestedKeys.Clear();
        XbrlException entryEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            XbrlDtsLoader.LoadFromCatalog(catalog, Provider, ["https://example.invalid/tax/broken-entry.xsd"]));
        entryEx.FailureKind.ShouldBe(XbrlFailureKind.InvalidTaxonomy);
        entryEx.Code.ShouldBe("CXML_XBRL_REF_NOT_FOUND");
        requestedKeys.ShouldBe(["tax/missing-entry.xsd"]);

        // 2. NotMapped URI falls through to <system> cleanly.
        requestedKeys.Clear();
        XbrlDts sysDts = XbrlDtsLoader.LoadFromCatalog(catalog, Provider, ["https://example.invalid/tax/sys-only.xsd"]);
        sysDts.LoadedDocuments.ShouldHaveSingleItem();
        requestedKeys.ShouldBe(["tax/fallback-entry.xsd"]);

        // 3. MappedNotFound on raw relative import does NOT fall through to <system> or direct ResolveResource.
        requestedKeys.Clear();
        XbrlException rawEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            XbrlDtsLoader.LoadFromCatalog(catalog, Provider, ["http://example.invalid/tax/raw-import-entry.xsd"]));
        rawEx.FailureKind.ShouldBe(XbrlFailureKind.InvalidTaxonomy);
        rawEx.Code.ShouldBe("CXML_XBRL_REF_NOT_FOUND");
        requestedKeys.ShouldBe(["tax/raw-import-entry.xsd", "tax/nonexistent-raw.xsd"]);

        // 4. MappedNotFound on combined relative import does NOT fall through to <system> or direct ResolveResource.
        requestedKeys.Clear();
        XbrlException combEx = ShouldlyTestExtensions.ShouldThrowExact<XbrlException>(() =>
            XbrlDtsLoader.LoadFromCatalog(catalog, Provider, ["http://example.invalid/tax/comb-import-entry.xsd"]));
        combEx.FailureKind.ShouldBe(XbrlFailureKind.InvalidTaxonomy);
        combEx.Code.ShouldBe("CXML_XBRL_REF_NOT_FOUND");
        requestedKeys.ShouldBe(["tax/comb-import-entry.xsd", "tax/nonexistent-comb.xsd"]);
    }
}
