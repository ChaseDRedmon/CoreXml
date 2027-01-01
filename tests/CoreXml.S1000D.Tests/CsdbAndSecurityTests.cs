using System.IO.Compression;
using System.Text;
using CoreXml.Dom;
using CoreXml.Packaging.Zip;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.S1000D.Tests;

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
            w.Finish();
        }

        return ms.ToArray();
    }

    [Test]
    public void CsdbPackageReader_zip_validates_brex_sanitizes_svg_and_blocks_ssrf()
    {
        byte[] zipBytes = BuildSyntheticCsdbZip();
        using var ms = new MemoryStream(zipBytes);
        using CsdbPackageReader csdb = CsdbPackageReader.OpenZip(ms);

        csdb.IsZipBacked.ShouldBeTrue();
        BrexValidationResult brexRes = csdb.ValidateBrex(DmcParser.Parse(SampleDmc));
        brexRes.IsValid.ShouldBeTrue();

        // Resolve valid in-CSDB xlink:href
        ReadOnlyMemory<byte>? dmBytes = csdb.TryReadDataModuleBytes(DmcParser.Parse(SampleDmc));
        dmBytes.ShouldNotBeNull();
        using (XmlDocument dmDoc = XmlDocument.Parse(dmBytes.Value.Span))
        {
            IReadOnlyList<CsdbIcnReference> refs = csdb.ResolveIcnReferences(dmDoc);
            refs.ShouldHaveSingleItem();
            refs[0].ParsedIcn.ShouldNotBeNull();
            refs[0].ParsedIcn!.HasExtendedIssueNumber.ShouldBeTrue();
        }

        // SVG ICN sanitization strips script & onclick
        SanitizedIcnResult sanitized = csdb.ReadAndSanitizeSvgIcn(SampleIcn);
        string cleanSvg = Encoding.UTF8.GetString(sanitized.SanitizedUtf8Bytes);
        cleanSvg.ShouldNotContain("script",Shouldly.Case.Insensitive);
        cleanSvg.ShouldNotContain("onclick",Shouldly.Case.Insensitive);
        sanitized.Report.StrippedElementCount.ShouldBe(1);
        sanitized.Report.StrippedAttributeCount.ShouldBe(1);

        // SSRF blocked on direct xlink:href WITHOUT xlink:type="simple"
        const string evilUrl = "https://169.254.169.254/latest/meta-data/iam/";
        using (XmlDocument ssrfDoc = XmlDocument.Parse($"<dmodule xmlns:xlink=\"http://www.w3.org/1999/xlink\"><graphic xlink:href=\"{evilUrl}\"/></dmodule>"))
        {
            S1000DException ssrfEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdb.ResolveIcnReferences(ssrfDoc));
            ssrfEx.FailureKind.ShouldBe(S1000DFailureKind.ExternalReferenceProhibited);
            ssrfEx.Message.ShouldNotContain(evilUrl,Shouldly.Case.Sensitive);
            ssrfEx.Message.ShouldNotContain("169.254",Shouldly.Case.Sensitive);
            ssrfEx.InnerException.ShouldBeNull();
        }

        // Path traversal blocked
        S1000DException travEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdb.ReadAndSanitizeSvgIcn("../outside-secret.svg"));
        travEx.FailureKind.ShouldBe(S1000DFailureKind.PathTraversalBlocked);
        travEx.Message.ShouldNotContain("outside-secret",Shouldly.Case.Sensitive);
    }

    [Test]
    public void CsdbPackageReader_refuses_dtd_by_default_and_supports_opt_in_jailed_unparsed_icns()
    {
        byte[] zipBytes = BuildSyntheticCsdbZip();

        // Default mode refuses DTD unconditionally
        using (var msDefault = new MemoryStream(zipBytes))
        using (CsdbPackageReader csdbDefault = CsdbPackageReader.OpenZip(msDefault))
        {
            S1000DException disabledEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdbDefault.ReadWithDtdInfoset("dm_dtd.xml"));
            disabledEx.FailureKind.ShouldBe(S1000DFailureKind.DtdProhibited);
            disabledEx.InnerException.ShouldBeNull();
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
            result.UnparsedEntities.ShouldHaveSingleItem();
            result.UnparsedEntities[0].EntityName.ShouldBe("fig1");
            result.UnparsedEntities[0].NotationName.ShouldBe("svg");
            result.UnparsedEntities[0].ParsedIcn.ShouldNotBeNull();
        }

        // External network XXE refused without leaking URL
        S1000DException xxeEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdbOptIn.ReadWithDtdInfoset("dm_xxe.xml"));
        xxeEx.FailureKind.ShouldBe(S1000DFailureKind.DtdProhibited);
        xxeEx.Message.ShouldNotContain("evil.example",Shouldly.Case.Sensitive);
        xxeEx.InnerException.ShouldBeNull();

        // Entity bomb refused
        S1000DException bombEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdbOptIn.ReadWithDtdInfoset("dm_bomb.xml"));
        bombEx.FailureKind.ShouldBe(S1000DFailureKind.DtdProhibited);
        bombEx.InnerException.ShouldBeNull();
    }

    [Test]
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
            csdb.IsZipBacked.ShouldBeFalse();

            // Sibling prefix-confusion / traversal attempt
            S1000DException sibEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdb.ReadAssetBytes("../csdb2/itar_secret.xml", 4096));
            sibEx.FailureKind.ShouldBe(S1000DFailureKind.PathTraversalBlocked);
            sibEx.Message.ShouldNotContain(tempBase,Shouldly.Case.Sensitive);
            sibEx.Message.ShouldNotContain("itar_secret",Shouldly.Case.Sensitive);
            sibEx.InnerException.ShouldBeNull();

            // Missing file error does not leak local filesystem path
            S1000DException missEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdb.ReadAssetBytes("missing_private_doc.xml", 4096));
            missEx.FailureKind.ShouldBe(S1000DFailureKind.AssetNotFound);
            missEx.Message.ShouldNotContain(tempBase,Shouldly.Case.Sensitive);
            missEx.Message.ShouldNotContain("missing_private_doc",Shouldly.Case.Sensitive);
            missEx.InnerException.ShouldBeNull();

            if (symlinkCreated)
            {
                S1000DException symEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdb.ReadAssetBytes("escape_link.xml", 4096));
                symEx.FailureKind.ShouldBe(S1000DFailureKind.PathTraversalBlocked);
                symEx.Message.ShouldNotContain(tempBase,Shouldly.Case.Sensitive);
                symEx.Message.ShouldNotContain("ITAR-SECRET",Shouldly.Case.Sensitive);
                symEx.InnerException.ShouldBeNull();
            }

            // Caller CatalogOptions is not mutated
            var callerCatOpts = new CoreXml.Catalogs.XmlCatalogOptions { PrivacySafeDiagnostics = false };
            using (CsdbPackageReader csdb2 = CsdbPackageReader.OpenDirectory(csdbRoot, new CsdbPackageOptions { CatalogOptions = callerCatOpts }))
            {
                callerCatOpts.PrivacySafeDiagnostics.ShouldBeFalse();
                ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdb2.ReadAssetBytes(" //evil.example/a.svg", 1024));
                ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdb2.ReadAssetBytes("a%2e%2e/secret.svg", 1024));
                ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdb2.ReadAssetBytes("a.svg?x=1", 1024));
                ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdb2.ReadAssetBytes("a.svg#frag", 1024));
            }
        }
        finally
        {
            if (Directory.Exists(tempBase))
                Directory.Delete(tempBase, recursive: true);
        }
    }

    [Test]
    public void CsdbPackageReader_rejects_control_chars_in_dtd_unparsed_entity_system_id()
    {
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter w = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            w.AddEntry("bad_sysid.xml", Encoding.UTF8.GetBytes("<!DOCTYPE dmodule [<!NOTATION svg SYSTEM \"svg\"><!ENTITY fig1 SYSTEM \"foo\nbar.svg\" NDATA svg>]><dmodule/>"));
            w.Finish();
        }

        ms.Position = 0;
        using CsdbPackageReader csdb = CsdbPackageReader.OpenZip(ms, new CsdbPackageOptions { EnableDtdInfosetForUnparsedEntities = true });
        S1000DException ex = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdb.ReadWithDtdInfoset("bad_sysid.xml"));
        ex.FailureKind.ShouldBe(S1000DFailureKind.ExternalReferenceProhibited);
        ex.InnerException.ShouldBeNull();
    }

    [Test]
    public void CsdbPackageReader_ReadAssetBytes_EnforcesExactMaxBytesBoundary()
    {
        byte[] payload = Encoding.UTF8.GetBytes("<dmodule><content/></dmodule>");
        using var ms = new MemoryStream();
        using (XmlZipPackageWriter w = XmlZipPackageWriter.Create(ms, leaveOpen: true))
        {
            w.AddEntry("dm.xml", payload, CompressionLevel.Fastest);
            w.Finish();
        }

        ms.Position = 0;
        using CsdbPackageReader csdb = CsdbPackageReader.OpenZip(ms);
        csdb.ReadAssetBytes("dm.xml", payload.Length).ShouldBe(payload);

        S1000DException over = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => csdb.ReadAssetBytes("dm.xml", payload.Length - 1));
        over.FailureKind.ShouldBe(S1000DFailureKind.LimitExceeded);
    }
    [TestCase("file://host/share",S1000DFailureKind.ExternalReferenceProhibited)]
    [TestCase("file://host/share/dm.xml",S1000DFailureKind.ExternalReferenceProhibited)]
    [TestCase(" file://host/share/dm.xml",S1000DFailureKind.ExternalReferenceProhibited)]
    [TestCase("file:///etc/passwd",S1000DFailureKind.ExternalReferenceProhibited)]
    [TestCase("https://evil.example/dm.xml",S1000DFailureKind.ExternalReferenceProhibited)]
    [TestCase(@"\\host\share\dm.xml",S1000DFailureKind.PathTraversalBlocked)]
    [TestCase("//host/share/dm.xml",S1000DFailureKind.PathTraversalBlocked)]
    [TestCase(" //evil.example/a.svg",S1000DFailureKind.PathTraversalBlocked)]
    public void CsdbPackageReader_classifies_file_host_share_as_external_reference_and_unc_as_traversal(
        string disallowedRef,
        S1000DFailureKind expectedFailureKind)
    {
        byte[] zipBytes = BuildSyntheticCsdbZip();
        using (var ms = new MemoryStream(zipBytes))
        using (CsdbPackageReader zipCsdb = CsdbPackageReader.OpenZip(ms))
        {
            S1000DException zipEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => zipCsdb.ReadAssetBytes(disallowedRef, 1024));
            zipEx.FailureKind.ShouldBe(expectedFailureKind);
            zipEx.Message.ShouldNotContain("host/share",Shouldly.Case.Sensitive);
            zipEx.InnerException.ShouldBeNull();

            if (expectedFailureKind == S1000DFailureKind.ExternalReferenceProhibited)
            {
                using XmlDocument doc = XmlDocument.Parse($"<dmodule xmlns:xlink=\"http://www.w3.org/1999/xlink\"><graphic xlink:href=\"{disallowedRef}\"/></dmodule>");
                S1000DException icnEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => zipCsdb.ResolveIcnReferences(doc));
                icnEx.FailureKind.ShouldBe(S1000DFailureKind.ExternalReferenceProhibited);
                icnEx.InnerException.ShouldBeNull();
            }
        }

        string tempDir = Path.Combine(Path.GetTempPath(), "stx-s1000d-scheme-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            using CsdbPackageReader dirCsdb = CsdbPackageReader.OpenDirectory(tempDir);
            S1000DException dirEx = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => dirCsdb.ReadAssetBytes(disallowedRef, 1024));
            dirEx.FailureKind.ShouldBe(expectedFailureKind);
            dirEx.Message.ShouldNotContain("host/share",Shouldly.Case.Sensitive);
            dirEx.InnerException.ShouldBeNull();
        }
        finally
        {
            if (Directory.Exists(tempDir))
                Directory.Delete(tempDir, recursive: true);
        }
    }
}
