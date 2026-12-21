using System.IO.Compression;
using System.Text;
using System.Text.Xml.Dom;
using System.Text.Xml.Packaging.Zip;
using System.Text.Xml.S1000D;
using Xunit;

namespace SystemTextXml.S1000D.Tests;

public sealed class CsdbAndSecurityTests
{
    private const string SampleDmc = "DMC-AEROX-A-29-10-00-00A-040A-A_00001-00_EN-US.XML";
    private const string SampleBrexDmc = "DMC-AEROX-A-00-00-00-00A-022A-D_00001-00_EN-US.XML";
    private const string SampleIcn = "ICN-AEROX-A-291000-0-U8025-00001-A-00001-01.SVG";

    private static byte[] BuildSyntheticCsdbZip(string? extraSvg = null, string? extraDmXml = null)
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter w = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            w.AddEntry("catalog.xml", Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <system systemId="urn:s1000d:entity:bolt" uri="entities/bolt.ent"/>
                </catalog>
                """));
            w.AddEntry("entities/bolt.ent", Encoding.UTF8.GetBytes("<!ENTITY PARTNO 'BOLT-42'>"));
            w.AddEntry(SampleBrexDmc, Encoding.UTF8.GetBytes("""
                <dmodule>
                  <identAndStatusSection><dmStatus/></identAndStatusSection>
                  <content>
                    <brex><contextRules><structureObjectRuleGroup>
                      <structureObjectRule><objectPath allowedObjectFlag="2">//description</objectPath></structureObjectRule>
                    </structureObjectRuleGroup></contextRules></brex>
                  </content>
                </dmodule>
                """));
            w.AddEntry(SampleDmc, Encoding.UTF8.GetBytes(extraDmXml ?? $"""
                <dmodule xmlns:xlink="http://www.w3.org/1999/xlink">
                  <identAndStatusSection>
                    <dmStatus>
                      <brexDmRef><dmRef><dmRefIdent>
                        <dmCode modelIdentCode="AEROX" systemDiffCode="A" systemCode="00" subSystemCode="0" subSubSystemCode="0"
                                assyCode="00" disassyCode="00" disassyCodeVariant="A" infoCode="022" infoCodeVariant="A" itemLocationCode="D"/>
                      </dmRefIdent></dmRef></brexDmRef>
                    </dmStatus>
                  </identAndStatusSection>
                  <content>
                    <description>
                      <figure><graphic xlink:type="simple" xlink:href="{SampleIcn}"/></figure>
                    </description>
                  </content>
                </dmodule>
                """));
            w.AddEntry(SampleIcn, Encoding.UTF8.GetBytes(extraSvg ?? """
                <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 10 10">
                  <script>alert('xss')</script>
                  <rect width="8" height="8" onclick="evil()"/>
                </svg>
                """));
            w.AddEntry("dm_dtd.xml", Encoding.UTF8.GetBytes($"""
                <!DOCTYPE dmodule [
                  <!NOTATION svg SYSTEM "svg">
                  <!ENTITY fig1 SYSTEM "{SampleIcn}" NDATA svg>
                ]>
                <dmodule><content><figure infoEntityIdent="fig1"/></content></dmodule>
                """));
            w.AddEntry("dm_xxe.xml", Encoding.UTF8.GetBytes("""
                <!DOCTYPE dmodule [
                  <!ENTITY ext SYSTEM "https://evil.example.invalid/secret.txt">
                ]>
                <dmodule>&ext;</dmodule>
                """));
            w.AddEntry("dm_bomb.xml", Encoding.UTF8.GetBytes("""
                <!DOCTYPE dmodule [
                  <!ENTITY lol "lol">
                  <!ENTITY lol2 "&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;&lol;">
                  <!ENTITY lol3 "&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;&lol2;">
                  <!ENTITY lol4 "&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;&lol3;">
                ]>
                <dmodule>&lol4;</dmodule>
                """));
        }

        return ms.ToArray();
    }

    [Fact]
    public void CsdbPackageReader_zip_validates_brex_sanitizes_svg_and_blocks_ssrf()
    {
        byte[] zipBytes = BuildSyntheticCsdbZip();
        using var ms = new MemoryStream(zipBytes);
        using CsdbPackageReader csdb = CsdbPackageReader.OpenZip(ms);

        Assert.True(csdb.IsZipBacked);
        BrexValidationResult brexRes = csdb.ValidateBrex(DmcParser.Parse(SampleDmc));
        Assert.True(brexRes.IsValid);

        // Resolve valid in-CSDB xlink:href
        ReadOnlyMemory<byte>? dmBytes = csdb.TryReadDataModuleBytes(DmcParser.Parse(SampleDmc));
        Assert.NotNull(dmBytes);
        using (XmlDocument dmDoc = XmlDocument.Parse(dmBytes.Value.Span))
        {
            IReadOnlyList<CsdbIcnReference> refs = csdb.ResolveIcnReferences(dmDoc);
            Assert.Single(refs);
            Assert.NotNull(refs[0].ParsedIcn);
            Assert.True(refs[0].ParsedIcn!.HasExtendedIssueNumber);
        }

        // SVG ICN sanitization strips script & onclick
        SanitizedIcnResult sanitized = csdb.ReadAndSanitizeSvgIcn(SampleIcn);
        string cleanSvg = Encoding.UTF8.GetString(sanitized.SanitizedUtf8Bytes);
        Assert.DoesNotContain("script", cleanSvg, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("onclick", cleanSvg, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, sanitized.Report.StrippedElementCount);
        Assert.Equal(1, sanitized.Report.StrippedAttributeCount);

        // SSRF blocked on direct xlink:href WITHOUT xlink:type="simple"
        const string evilUrl = "https://169.254.169.254/latest/meta-data/iam/";
        using (XmlDocument ssrfDoc = XmlDocument.Parse($"<dmodule xmlns:xlink=\"http://www.w3.org/1999/xlink\"><graphic xlink:href=\"{evilUrl}\"/></dmodule>"))
        {
            S1000DException ssrfEx = Assert.Throws<S1000DException>(() => csdb.ResolveIcnReferences(ssrfDoc));
            Assert.Equal(S1000DFailureKind.ExternalReferenceProhibited, ssrfEx.FailureKind);
            Assert.DoesNotContain(evilUrl, ssrfEx.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("169.254", ssrfEx.Message, StringComparison.Ordinal);
            Assert.Null(ssrfEx.InnerException);
        }

        // Path traversal blocked
        S1000DException travEx = Assert.Throws<S1000DException>(() => csdb.ReadAndSanitizeSvgIcn("../outside-secret.svg"));
        Assert.Equal(S1000DFailureKind.PathTraversalBlocked, travEx.FailureKind);
        Assert.DoesNotContain("outside-secret", travEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void CsdbPackageReader_refuses_dtd_by_default_and_supports_opt_in_jailed_unparsed_icns()
    {
        byte[] zipBytes = BuildSyntheticCsdbZip();

        // Default mode refuses DTD unconditionally
        using (var msDefault = new MemoryStream(zipBytes))
        using (CsdbPackageReader csdbDefault = CsdbPackageReader.OpenZip(msDefault))
        {
            S1000DException disabledEx = Assert.Throws<S1000DException>(() => csdbDefault.ReadWithDtdInfoset("dm_dtd.xml"));
            Assert.Equal(S1000DFailureKind.DtdProhibited, disabledEx.FailureKind);
            Assert.Null(disabledEx.InnerException);
        }

        // Opt-in catalog-jailed mode extracts unparsed ICN entities, blocks XXE network fetch and entity bombs
        using var msOptIn = new MemoryStream(zipBytes);
        var opts = new CsdbPackageOptions
        {
            EnableDtdInfosetForUnparsedEntities = true,
            MaxCharactersFromEntities = 100,
        };
        using CsdbPackageReader csdbOptIn = CsdbPackageReader.OpenZip(msOptIn, opts);

        using (CsdbDtdDocumentResult result = csdbOptIn.ReadWithDtdInfoset("dm_dtd.xml"))
        {
            Assert.Single(result.UnparsedEntities);
            Assert.Equal("fig1", result.UnparsedEntities[0].EntityName);
            Assert.Equal("svg", result.UnparsedEntities[0].NotationName);
            Assert.NotNull(result.UnparsedEntities[0].ParsedIcn);
        }

        // External network XXE refused without leaking URL
        S1000DException xxeEx = Assert.Throws<S1000DException>(() => csdbOptIn.ReadWithDtdInfoset("dm_xxe.xml"));
        Assert.Equal(S1000DFailureKind.DtdProhibited, xxeEx.FailureKind);
        Assert.DoesNotContain("evil.example", xxeEx.Message, StringComparison.Ordinal);
        Assert.Null(xxeEx.InnerException);

        // Entity bomb refused
        S1000DException bombEx = Assert.Throws<S1000DException>(() => csdbOptIn.ReadWithDtdInfoset("dm_bomb.xml"));
        Assert.Equal(S1000DFailureKind.DtdProhibited, bombEx.FailureKind);
        Assert.Null(bombEx.InnerException);
    }

    [Fact]
    public void CsdbPackageReader_directory_mode_enforces_containment_symlink_and_privacy_safe_errors()
    {
        string tempBase = Path.Combine(Path.GetTempPath(), "stx-s1000d-test-" + Guid.NewGuid().ToString("N"));
        string csdbRoot = Path.Combine(tempBase, "csdb");
        string siblingRoot = Path.Combine(tempBase, "csdb2");
        Directory.CreateDirectory(csdbRoot);
        Directory.CreateDirectory(siblingRoot);
        try
        {
            string secretFile = Path.Combine(siblingRoot, "itar_secret.xml");
            File.WriteAllText(secretFile, "<dmodule>ITAR-SECRET-PAYLOAD</dmodule>");
            File.WriteAllText(Path.Combine(csdbRoot, SampleIcn), "<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"0 0 1 1\"/>");

            // Create symlink escaping to sibling dir if OS allows unprivileged symlinks
            string linkPath = Path.Combine(csdbRoot, "escape_link.xml");
            bool symlinkCreated = false;
            try
            {
                File.CreateSymbolicLink(linkPath, secretFile);
                symlinkCreated = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // Skip symlink creation assertion on restricted Windows environments.
            }

            using CsdbPackageReader csdb = CsdbPackageReader.OpenDirectory(csdbRoot);
            Assert.False(csdb.IsZipBacked);

            // Sibling prefix-confusion / traversal attempt
            S1000DException sibEx = Assert.Throws<S1000DException>(() => csdb.ReadAssetBytes("../csdb2/itar_secret.xml", 4096));
            Assert.Equal(S1000DFailureKind.PathTraversalBlocked, sibEx.FailureKind);
            Assert.DoesNotContain(tempBase, sibEx.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("itar_secret", sibEx.Message, StringComparison.Ordinal);
            Assert.Null(sibEx.InnerException);

            // Missing file error does not leak local filesystem path
            S1000DException missEx = Assert.Throws<S1000DException>(() => csdb.ReadAssetBytes("missing_private_doc.xml", 4096));
            Assert.Equal(S1000DFailureKind.AssetNotFound, missEx.FailureKind);
            Assert.DoesNotContain(tempBase, missEx.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("missing_private_doc", missEx.Message, StringComparison.Ordinal);
            Assert.Null(missEx.InnerException);

            if (symlinkCreated)
            {
                S1000DException symEx = Assert.Throws<S1000DException>(() => csdb.ReadAssetBytes("escape_link.xml", 4096));
                Assert.Equal(S1000DFailureKind.PathTraversalBlocked, symEx.FailureKind);
                Assert.DoesNotContain(tempBase, symEx.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("ITAR-SECRET", symEx.Message, StringComparison.Ordinal);
                Assert.Null(symEx.InnerException);
            }

            // Caller CatalogOptions is not mutated
            var callerCatOpts = new System.Text.Xml.Catalogs.XmlCatalogOptions { PrivacySafeDiagnostics = false };
            using (CsdbPackageReader csdb2 = CsdbPackageReader.OpenDirectory(csdbRoot, new CsdbPackageOptions { CatalogOptions = callerCatOpts }))
            {
                Assert.False(callerCatOpts.PrivacySafeDiagnostics);
                Assert.Throws<S1000DException>(() => csdb2.ReadAssetBytes(" //evil.example/a.svg", 1024));
                Assert.Throws<S1000DException>(() => csdb2.ReadAssetBytes("a%2e%2e/secret.svg", 1024));
                Assert.Throws<S1000DException>(() => csdb2.ReadAssetBytes("a.svg?x=1", 1024));
                Assert.Throws<S1000DException>(() => csdb2.ReadAssetBytes("a.svg#frag", 1024));
            }
        }
        finally
        {
            if (Directory.Exists(tempBase))
                Directory.Delete(tempBase, recursive: true);
        }
    }

    [Fact]
    public void CsdbPackageReader_rejects_control_chars_in_dtd_unparsed_entity_system_id()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter w = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            w.AddEntry("bad_sysid.xml", Encoding.UTF8.GetBytes("<!DOCTYPE dmodule [<!NOTATION svg SYSTEM \"svg\"><!ENTITY fig1 SYSTEM \"foo\nbar.svg\" NDATA svg>]><dmodule/>"));
        }

        ms.Position = 0;
        using CsdbPackageReader csdb = CsdbPackageReader.OpenZip(ms, new CsdbPackageOptions { EnableDtdInfosetForUnparsedEntities = true });
        S1000DException ex = Assert.Throws<S1000DException>(() => csdb.ReadWithDtdInfoset("bad_sysid.xml"));
        Assert.Equal(S1000DFailureKind.ExternalReferenceProhibited, ex.FailureKind);
        Assert.Null(ex.InnerException);
    }

    [Fact]
    public void CsdbPackageReader_ReadAssetBytes_EnforcesExactMaxBytesBoundary()
    {
        byte[] payload = Encoding.UTF8.GetBytes("<dmodule><content/></dmodule>");
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter w = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            w.AddEntry("dm.xml", payload, CompressionLevel.Fastest);
        }

        ms.Position = 0;
        using CsdbPackageReader csdb = CsdbPackageReader.OpenZip(ms);
        Assert.Equal(payload, csdb.ReadAssetBytes("dm.xml", payload.Length));

        S1000DException over = Assert.Throws<S1000DException>(() => csdb.ReadAssetBytes("dm.xml", payload.Length - 1));
        Assert.Equal(S1000DFailureKind.LimitExceeded, over.FailureKind);
    }

    [Theory]
    [InlineData("file://host/share", S1000DFailureKind.ExternalReferenceProhibited)]
    [InlineData("file://host/share/dm.xml", S1000DFailureKind.ExternalReferenceProhibited)]
    [InlineData(" file://host/share/dm.xml", S1000DFailureKind.ExternalReferenceProhibited)]
    [InlineData("file:///etc/passwd", S1000DFailureKind.ExternalReferenceProhibited)]
    [InlineData("https://evil.example/dm.xml", S1000DFailureKind.ExternalReferenceProhibited)]
    [InlineData(@"\\host\share\dm.xml", S1000DFailureKind.PathTraversalBlocked)]
    [InlineData("//host/share/dm.xml", S1000DFailureKind.PathTraversalBlocked)]
    [InlineData(" //evil.example/a.svg", S1000DFailureKind.PathTraversalBlocked)]
    public void CsdbPackageReader_classifies_file_host_share_as_external_reference_and_unc_as_traversal(
        string disallowedRef,
        S1000DFailureKind expectedFailureKind)
    {
        byte[] zipBytes = BuildSyntheticCsdbZip();
        using (var ms = new MemoryStream(zipBytes))
        using (CsdbPackageReader zipCsdb = CsdbPackageReader.OpenZip(ms))
        {
            S1000DException zipEx = Assert.Throws<S1000DException>(() => zipCsdb.ReadAssetBytes(disallowedRef, 1024));
            Assert.Equal(expectedFailureKind, zipEx.FailureKind);
            Assert.DoesNotContain("host/share", zipEx.Message, StringComparison.Ordinal);
            Assert.Null(zipEx.InnerException);

            if (expectedFailureKind == S1000DFailureKind.ExternalReferenceProhibited)
            {
                using XmlDocument doc = XmlDocument.Parse($"<dmodule xmlns:xlink=\"http://www.w3.org/1999/xlink\"><graphic xlink:href=\"{disallowedRef}\"/></dmodule>");
                S1000DException icnEx = Assert.Throws<S1000DException>(() => zipCsdb.ResolveIcnReferences(doc));
                Assert.Equal(S1000DFailureKind.ExternalReferenceProhibited, icnEx.FailureKind);
                Assert.Null(icnEx.InnerException);
            }
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "stx-s1000d-scheme-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            using CsdbPackageReader dirCsdb = CsdbPackageReader.OpenDirectory(tempDir);
            S1000DException dirEx = Assert.Throws<S1000DException>(() => dirCsdb.ReadAssetBytes(disallowedRef, 1024));
            Assert.Equal(expectedFailureKind, dirEx.FailureKind);
            Assert.DoesNotContain("host/share", dirEx.Message, StringComparison.Ordinal);
            Assert.Null(dirEx.InnerException);
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
