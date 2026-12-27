using System.Text;
using CoreXml.Catalogs;
using CoreXml.XInclude;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Catalogs.Tests;

public sealed class CatalogSecurityTests
{
    [TestCase("http://evil.invalid/a.xsd")]
    [TestCase("https://evil.invalid/a.xsd")]
    [TestCase("ftp://evil.invalid/a.xsd")]
    [TestCase("data:text/xml,%3Ca/%3E")]
    public void Rejects_NetworkSchemes_FailClosed(string forbiddenUri)
    {
        string tempDir = CreateTempDir();
        try
        {
            string catalogXml = $"""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="urn:test:evil" uri="{forbiddenUri}"/>
                </catalog>
                """;
            XmlCatalog catalog = XmlCatalog.Parse(catalogXml);
            var resolver = new CatalogRestrictedResolver(catalog, tempDir);

            var ex1 = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => resolver.ResolveResource(forbiddenUri));
            ex1.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);

            var ex2 = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => resolver.TryResolveUriBytes("urn:test:evil", out _, out _));
            ex2.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
    [TestCase(@"\\server\share\secret.xml")]
    [TestCase("//server/share/secret.xml")]
    [TestCase("file://server/share/secret.xml")]
    public void Rejects_UncPaths_FailClosed(string uncPath)
    {
        string tempDir = CreateTempDir();
        try
        {
            XmlCatalog catalog = XmlCatalog.Parse($"""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="urn:test:unc" uri="{uncPath}"/>
                </catalog>
                """);
            var resolver = new CatalogRestrictedResolver(catalog, tempDir);

            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => resolver.TryResolveUriBytes("urn:test:unc", out _, out _));
            ex.FailureKind.ShouldBe(XmlCatalogFailureKind.UncPathProhibited);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public void Rejects_PathTraversal_AndPrivacySafeDiagnosticsHideHostPaths()
    {
        string tempDir = CreateTempDir();
        string outsideFile = Path.Combine(Path.GetDirectoryName(tempDir)!, $"stx-secret-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(outsideFile, "<secret/>");
            string relEscape = "../" + Path.GetFileName(outsideFile);
            XmlCatalog catalog = XmlCatalog.Parse($"""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="urn:test:escape" uri="{relEscape}"/>
                </catalog>
                """);

            var privacyOptions = new XmlCatalogOptions { PrivacySafeDiagnostics = true };
            var resolver = new CatalogRestrictedResolver(catalog, tempDir, privacyOptions);

            var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => resolver.TryResolveUriBytes("urn:test:escape", out _, out _));
            ex.FailureKind.ShouldBe(XmlCatalogFailureKind.PathTraversal);
            ex.Message.ShouldNotContain(tempDir,Shouldly.Case.Sensitive);
            ex.Message.ShouldNotContain(Path.GetFileName(outsideFile),Shouldly.Case.Sensitive);
            ex.CatalogUri.ShouldBeNull();
        }
        finally
        {
            if (File.Exists(outsideFile))
                File.Delete(outsideFile);
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public void Rejects_SymlinkEscape_OnFileAndDirectorySegments()
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            return;

        string rootDir = CreateTempDir();
        string outsideDir = CreateTempDir();
        try
        {
            string secretFile = Path.Combine(outsideDir, "secret.xsd");
            File.WriteAllText(secretFile, "<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'/>");

            string subDir = Path.Combine(rootDir, "sub");
            Directory.CreateDirectory(subDir);

            string fileLink = Path.Combine(subDir, "escape-file.xsd");
            string dirLink = Path.Combine(subDir, "escape-dir");
            try
            {
                File.CreateSymbolicLink(fileLink, secretFile);
                Directory.CreateSymbolicLink(dirLink, outsideDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return; // Environment does not permit creating symlinks.
            }

            XmlCatalog catalog = XmlCatalog.Parse("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="urn:escape:file" uri="sub/escape-file.xsd"/>
                  <uri name="urn:escape:dir" uri="sub/escape-dir/secret.xsd"/>
                </catalog>
                """);

            var privacyOptions = new XmlCatalogOptions { PrivacySafeDiagnostics = true };
            var resolver = new CatalogRestrictedResolver(catalog, rootDir, privacyOptions);

            var exFile = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => resolver.TryResolveUriBytes("urn:escape:file", out _, out _));
            exFile.FailureKind.ShouldBe(XmlCatalogFailureKind.SymlinkEscape);
            exFile.Message.ShouldNotContain(outsideDir,Shouldly.Case.Sensitive);

            var exDir = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => resolver.TryResolveUriBytes("urn:escape:dir", out _, out _));
            exDir.FailureKind.ShouldBe(XmlCatalogFailureKind.SymlinkEscape);
            exDir.Message.ShouldNotContain(outsideDir,Shouldly.Case.Sensitive);
        }
        finally
        {
            Directory.Delete(rootDir, recursive: true);
            Directory.Delete(outsideDir, recursive: true);
        }
    }

    [Test]
    public void Rejects_DtdInsideCatalog_AndAllowDtdIsAlwaysFalse()
    {
        var options = new XmlCatalogOptions();
        options.AllowDtd.ShouldBeFalse();

        const string dtdCatalog = """
            <!DOCTYPE catalog [
              <!ENTITY x "boom">
            ]>
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="urn:a" uri="a.xsd"/>
            </catalog>
            """;

        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => XmlCatalog.Parse(dtdCatalog, options));
        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.DtdProhibited);
    }

    [Test]
    public void Rejects_CyclicNextCatalog_AndDelegateChains()
    {
        var nextCycle = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["a.xml"] = Encoding.UTF8.GetBytes("""<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"><nextCatalog catalog="b.xml"/></catalog>"""),
            ["b.xml"] = Encoding.UTF8.GetBytes("""<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"><nextCatalog catalog="a.xml"/></catalog>"""),
        };

        var exNext = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            XmlCatalog.Parse(nextCycle["a.xml"].Span, new XmlCatalogOptions(), "a.xml", k => nextCycle.TryGetValue(k, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null));
        exNext.FailureKind.ShouldBe(XmlCatalogFailureKind.CyclicReference);

        var delCycle = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["a.xml"] = Encoding.UTF8.GetBytes("""<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"><delegateURI uriStartString="urn:x:" catalog="b.xml"/></catalog>"""),
            ["b.xml"] = Encoding.UTF8.GetBytes("""<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"><delegateURI uriStartString="urn:x:" catalog="a.xml"/></catalog>"""),
        };

        var exDel = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            XmlCatalog.Parse(delCycle["a.xml"].Span, new XmlCatalogOptions(), "a.xml", k => delCycle.TryGetValue(k, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null));
        exDel.FailureKind.ShouldBe(XmlCatalogFailureKind.CyclicReference);
    }

    [Test]
    public void Enforces_MaxEntries_MaxCatalogBytes_AndMaxDepthQuotas()
    {
        var tooManyEntries = XmlCatalog.Parse("""<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"><uri name="urn:1" uri="1.xsd"/></catalog>""");
        tooManyEntries.EntryCount.ShouldBe(1);

        var exEntries = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            XmlCatalog.Parse(
                """<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"><uri name="urn:1" uri="1.xsd"/><uri name="urn:2" uri="2.xsd"/></catalog>""",
                new XmlCatalogOptions { MaxEntries = 1 }));
        exEntries.FailureKind.ShouldBe(XmlCatalogFailureKind.LimitExceeded);

        var exBytes = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            XmlCatalog.Parse(
                """<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"><uri name="urn:1" uri="1.xsd"/></catalog>""",
                new XmlCatalogOptions { MaxCatalogBytes = 16 }));
        exBytes.FailureKind.ShouldBe(XmlCatalogFailureKind.LimitExceeded);

        var chain = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["c0.xml"] = Encoding.UTF8.GetBytes("""<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"><nextCatalog catalog="c1.xml"/></catalog>"""),
            ["c1.xml"] = Encoding.UTF8.GetBytes("""<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"><nextCatalog catalog="c2.xml"/></catalog>"""),
            ["c2.xml"] = Encoding.UTF8.GetBytes("""<catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"><uri name="urn:end" uri="end.xsd"/></catalog>"""),
        };

        var exDepth = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            XmlCatalog.Parse(chain["c0.xml"].Span, new XmlCatalogOptions { MaxNextCatalogDepth = 1 }, "c0.xml", k => chain.TryGetValue(k, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null));
        exDepth.FailureKind.ShouldBe(XmlCatalogFailureKind.MaxNextCatalogDepthExceeded);
    }

    [Test]
    public void VirtualContainerMode_HasZeroFilesystemAccess_AndBlocksTraversal()
    {
        var store = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["schemas/item.xsd"] = Encoding.UTF8.GetBytes("<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'/>"),
        };

        XmlCatalog catalog = XmlCatalog.Parse("""
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="urn:v:item" uri="schemas/item.xsd"/>
              <uri name="urn:v:escape" uri="../outside.xsd"/>
            </catalog>
            """);

        var resolver = new CatalogRestrictedResolver(catalog, key => store.TryGetValue(key, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null);
        resolver.IsVirtual.ShouldBeTrue();

        resolver.TryResolveUriBytes("urn:v:item", out ReadOnlyMemory<byte> bytes, out string? resolved).ShouldBeTrue();
        resolved.ShouldBe("schemas/item.xsd");
        (bytes.Length > 0).ShouldBeTrue();

        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => resolver.TryResolveUriBytes("urn:v:escape", out _, out _));
        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.PathTraversal);

        var exNull = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => resolver.ResolveResource("file:///schemas/item%00.xsd"));
        exNull.FailureKind.ShouldBe(XmlCatalogFailureKind.InvalidUri);
    }

    [Test]
    public void LazyUnlinkedCatalog_EnforcesSharedMaxEntries_AndParentDepth()
    {
        var store = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["child.xml"] = Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="urn:c1" uri="c1.xsd"/>
                  <uri name="urn:c2" uri="c2.xsd"/>
                </catalog>
                """),
            ["d1.xml"] = Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <nextCatalog catalog="d2.xml"/>
                </catalog>
                """),
            ["d2.xml"] = Encoding.UTF8.GetBytes("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="urn:deep" uri="deep.xsd"/>
                </catalog>
                """),
        };

        // Root has 2 entries; lazy child adds 2 more (total 4 > MaxEntries 3).
        XmlCatalog entryRoot = XmlCatalog.Parse("""
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="urn:r1" uri="r1.xsd"/>
              <nextCatalog catalog="child.xml"/>
            </catalog>
            """, baseUri: "root.xml");
        var entryResolver = new CatalogRestrictedResolver(
            entryRoot,
            key => store.TryGetValue(key, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new XmlCatalogOptions { MaxEntries = 3 });
        var exEntries = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => entryResolver.TryResolveUriBytes("urn:c1", out _, out _));
        exEntries.FailureKind.ShouldBe(XmlCatalogFailureKind.LimitExceeded);

        // Root -> d1.xml (depth 1) -> d2.xml (depth 2 > MaxNextCatalogDepth 1).
        XmlCatalog depthRoot = XmlCatalog.Parse("""
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <nextCatalog catalog="d1.xml"/>
            </catalog>
            """, new XmlCatalogOptions { MaxNextCatalogDepth = 1 }, baseUri: "depth-root.xml");
        var depthResolver = new CatalogRestrictedResolver(
            depthRoot,
            key => store.TryGetValue(key, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null,
            new XmlCatalogOptions { MaxNextCatalogDepth = 1 });
        var exDepth = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => depthResolver.TryResolveUriBytes("urn:deep", out _, out _));
        exDepth.FailureKind.ShouldBe(XmlCatalogFailureKind.MaxNextCatalogDepthExceeded);
    }

    [Test]
    public void NormalizeVirtualPath_PreservesLiteralHash_InsteadOfStrippingFragment()
    {
        var store = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["dir/file.xsd"] = Encoding.UTF8.GetBytes("<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'/>"),
        };

        XmlCatalog catalog = XmlCatalog.Parse("""
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="urn:hash:trav" uri="dir/file.xsd#../../secret"/>
              <uri name="urn:hash:escape" uri="dir/file.xsd#../../../../secret"/>
            </catalog>
            """);

        var resolver = new CatalogRestrictedResolver(
            catalog,
            key => store.TryGetValue(key, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null);
        resolver.TryResolveUriBytes("urn:hash:trav", out _, out _).ShouldBeFalse();
        XmlCatalogPathGuard.NormalizeVirtualPath("dir/file.xsd#../../secret", new XmlCatalogOptions()).ShouldBe("dir/secret");
        XmlCatalogPathGuard.NormalizeVirtualPath("dir/file.xsd#v2", new XmlCatalogOptions()).ShouldBe("dir/file.xsd#v2");
        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => resolver.TryResolveUriBytes("urn:hash:escape", out _, out _));
        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.PathTraversal);
    }
    [TestCase(true)]
    [TestCase(false)]
    public void IncludeAndExternalResolvers_NeverLeakHostFilesystemPathsInXmlBaseOrResolvedUri(bool privacySafe)
    {
        string tempDir = CreateTempDir();
        try
        {
            string commonDir = Path.Combine(tempDir, "common");
            string subDir = Path.Combine(tempDir, "sub");
            Directory.CreateDirectory(commonDir);
            Directory.CreateDirectory(subDir);
            string headerPath = Path.Combine(commonDir, "header.xml");
            string dtdPath = Path.Combine(commonDir, "ent.dtd");
            File.WriteAllText(headerPath, "<hdr>ok</hdr>");
            File.WriteAllText(dtdPath, "<!ENTITY hi 'hello'>");

            string headerFileUri = new Uri(headerPath).AbsoluteUri;
            string backslashRootedHeader = headerPath.Replace('/', '\\');
            string backslashRootedDtd = dtdPath.Replace('/', '\\');

            File.WriteAllText(Path.Combine(tempDir, "catalog.xml"), $"""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
                  <uri name="http://example.invalid/common/header.xml" uri="common/header.xml"/>
                  <uri name="http://example.invalid/common/file-uri.xml" uri="{headerFileUri}"/>
                  <uri name="http://example.invalid/common/backslash-rooted.xml" uri="{backslashRootedHeader}"/>
                  <uri name="http://example.invalid/common/dotdot.xml" uri="sub/../common/header.xml"/>
                  <public publicId="-//Test//Ent//EN" uri="common/ent.dtd"/>
                  <public publicId="-//Test//EntBackslash//EN" uri="{backslashRootedDtd}"/>
                  <public publicId="-//Test//EntDotDot//EN" uri="sub/../common/ent.dtd"/>
                </catalog>
                """);

            // LoadFromDirectory resolves relative entries against the canonical host directory (rooted mappedUri).
            XmlCatalog catalog = XmlCatalog.LoadFromDirectory(tempDir, "catalog.xml");

            var options = new XmlCatalogOptions { PrivacySafeDiagnostics = privacySafe };
            var includeResolver = new CatalogIncludeResolver(catalog, tempDir, options);

            foreach (string href in new[]
            {
                "http://example.invalid/common/header.xml",
                "http://example.invalid/common/file-uri.xml",
                "http://example.invalid/common/backslash-rooted.xml",
                "http://example.invalid/common/dotdot.xml",
            })
            {
                string docXml = $"""
                    <doc xmlns:xi="http://www.w3.org/2001/XInclude">
                      <xi:include href="{href}"/>
                    </doc>
                    """;
                string included = XmlIncludeProcessor.Process(docXml, new XmlIncludeOptions { Resolver = includeResolver });
                included.ShouldContain("<hdr",Shouldly.Case.Sensitive);
                included.ShouldContain("xml:base=\"common/header.xml\"",Shouldly.Case.Sensitive);
                included.ShouldNotContain(tempDir,Shouldly.Case.Insensitive);
                included.ShouldNotContain("..",Shouldly.Case.Sensitive);
                included.ShouldNotContain('\\');
            }

            var extResolver = new CatalogExternalResourceResolver(catalog, tempDir, options);
            foreach (string pubId in new[] { "-//Test//Ent//EN", "-//Test//EntBackslash//EN", "-//Test//EntDotDot//EN" })
            {
                using XmlExternalResource? resource = extResolver.Resolve(new XmlExternalResourceRequest(
                    XmlExternalResourceKind.ExternalDtdSubset,
                    entityName: null,
                    publicId: pubId,
                    systemId: string.Empty,
                    baseUri: "http://example.invalid/doc.xml"));
                resource.ShouldNotBeNull();
                resource.ResolvedUri.ShouldBe("common/ent.dtd");
                resource.ResolvedUri.ShouldNotContain(tempDir,Shouldly.Case.Insensitive);
            }

            // Cross-platform FormatCatalogUri redacts Unix, backslash-rooted, UNC, Windows drive, and file: paths when privacy-safe.
            var privacyOpts = new XmlCatalogOptions { PrivacySafeDiagnostics = true };
            privacyOpts.FormatCatalogUri("/secret/cat.xml").ShouldBeNull();
            privacyOpts.FormatCatalogUri(@"\secret\cat.xml").ShouldBeNull();
            privacyOpts.FormatCatalogUri(@"\\server\share\cat.xml").ShouldBeNull();
            privacyOpts.FormatCatalogUri(@"C:\secret\cat.xml").ShouldBeNull();
            privacyOpts.FormatCatalogUri("C:/secret/cat.xml").ShouldBeNull();
            privacyOpts.FormatCatalogUri("file:///secret/cat.xml").ShouldBeNull();
            privacyOpts.FormatCatalogUri("common/cat.xml").ShouldBe("common/cat.xml");
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Test]
    public void DefaultOptions_PrivacySafeDiagnostics_RedactsHostPathsAndInnerExceptions()
    {
        var defaultOpts = new XmlCatalogOptions();
        defaultOpts.PrivacySafeDiagnostics.ShouldBeTrue();

        string tempDir = CreateTempDir();
        string missingRoot = Path.Combine(tempDir, "does-not-exist-secret-dir");
        try
        {
            XmlCatalog catalog = XmlCatalog.Parse("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="urn:missing" uri="sub/missing-secret.xml"/>
                </catalog>
                """);

            // Missing root directory under default options must not leak host path.
            var rootEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => new CatalogRestrictedResolver(catalog, missingRoot));
            rootEx.FailureKind.ShouldBe(XmlCatalogFailureKind.ResourceNotFound);
            rootEx.CatalogUri.ShouldBeNull();
            rootEx.InnerException.ShouldBeNull();
            rootEx.ToString().ShouldNotContain(tempDir,Shouldly.Case.Insensitive);
            rootEx.ToString().ShouldNotContain("does-not-exist-secret-dir",Shouldly.Case.Insensitive);

            // Missing file read via ResolveResource under default options must not attach BCL FileNotFoundException with host path.
            var resolver = new CatalogRestrictedResolver(catalog, tempDir);
            var fileEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => resolver.ResolveResource("sub/missing-secret.xml"));
            fileEx.FailureKind.ShouldBe(XmlCatalogFailureKind.ResourceNotFound);
            fileEx.CatalogUri.ShouldBeNull();
            fileEx.InnerException.ShouldBeNull();
            fileEx.ToString().ShouldNotContain(tempDir,Shouldly.Case.Insensitive);
            fileEx.ToString().ShouldNotContain("missing-secret.xml",Shouldly.Case.Insensitive);

            // Explicit opt-out (PrivacySafeDiagnostics = false) retains detailed diagnostics and inner exception.
            var verboseResolver = new CatalogRestrictedResolver(catalog, tempDir, new XmlCatalogOptions { PrivacySafeDiagnostics = false });
            var verboseEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => verboseResolver.ResolveResource("sub/missing-secret.xml"));
            verboseEx.InnerException.ShouldNotBeNull();
            verboseEx.Message.ShouldContain("missing-secret.xml",Shouldly.Case.Insensitive);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"stx-cat-sec-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        // Resolve ancestor symlinks (e.g., macOS /var -> /private/var) so privacy assertions match canonical paths.
        XmlPathConfinementResult canonical = XmlPathConfinement.CanonicalizeRoot(path, XmlSymlinkRootPolicy.ResolveCanonical);
        return canonical.IsValid && canonical.CanonicalPath is not null ? canonical.CanonicalPath : path;
    }
}
