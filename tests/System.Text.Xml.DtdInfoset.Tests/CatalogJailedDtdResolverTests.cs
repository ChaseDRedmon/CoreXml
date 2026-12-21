using System.Text;
using System.Text.Xml;
using System.Text.Xml.Catalogs;
using System.Text.Xml.DtdInfoset;
using Xunit;

namespace SystemTextXml.DtdInfoset.Tests;

public sealed class CatalogJailedDtdResolverTests
{
    [Fact]
    public void InMemoryCatalog_SupportsOasisSubsetAndPrecedence()
    {
        byte[] rootCatalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <system systemId="urn:exact:sys" uri="dtd/exact.dtd"/>
              <rewriteSystem systemIdStartString="http://example.invalid/dita/" rewritePrefix="dita/"/>
              <rewriteSystem systemIdStartString="http://example.invalid/dita/v1.3/" rewritePrefix="dita13/"/>
              <delegateSystem systemIdStartString="http://delegated.invalid/" catalog="cat/sys-del.xml"/>
              <delegatePublic publicIdStartString="-//DEL//" catalog="cat/pub-del.xml"/>
              <group prefer="system" xml:base="grouped/">
                <public publicId="-//SYS-PREF//DTD X//EN" uri="should-not-match-with-sys.dtd"/>
              </group>
              <group prefer="public" xml:base="grouped/">
                <public publicId="-//PUB-PREF//DTD X//EN" uri="pub.dtd"/>
              </group>
              <nextCatalog catalog="cat/next.xml"/>
            </catalog>
            """u8.ToArray();

        byte[] sysDelCatalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <system systemId="http://delegated.invalid/a.dtd" uri="delegated.dtd"/>
            </catalog>
            """u8.ToArray();

        byte[] pubDelCatalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <public publicId="-//DEL//DTD Item//EN" uri="del-pub.dtd"/>
            </catalog>
            """u8.ToArray();

        byte[] nextCatalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <system systemId="urn:fallback:next" uri="next.dtd"/>
            </catalog>
            """u8.ToArray();

        var resources = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["cat/sys-del.xml"] = sysDelCatalog,
            ["cat/pub-del.xml"] = pubDelCatalog,
            ["cat/next.xml"] = nextCatalog,
            ["dtd/exact.dtd"] = "<!ATTLIST r k CDATA \"exact\">"u8.ToArray(),
            ["dita/t.dtd"] = "<!ATTLIST r k CDATA \"dita\">"u8.ToArray(),
            ["dita13/t.dtd"] = "<!ATTLIST r k CDATA \"dita13\">"u8.ToArray(),
            ["cat/delegated.dtd"] = "<!ATTLIST r k CDATA \"sysdel\">"u8.ToArray(),
            ["cat/del-pub.dtd"] = "<!ATTLIST r k CDATA \"pubdel\">"u8.ToArray(),
            ["grouped/pub.dtd"] = "<!ATTLIST r k CDATA \"pubpref\">"u8.ToArray(),
            ["cat/next.dtd"] = "<!ATTLIST r k CDATA \"next\">"u8.ToArray(),
        };

        CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromInMemoryCatalog(rootCatalog, resources);

        Assert.Equal("exact", ResolveAttr(resolver, publicId: null, systemId: "urn:exact:sys"));
        Assert.Equal("dita13", ResolveAttr(resolver, publicId: null, systemId: "http://example.invalid/dita/v1.3/t.dtd"));
        Assert.Equal("dita", ResolveAttr(resolver, publicId: null, systemId: "http://example.invalid/dita/t.dtd"));
        Assert.Equal("sysdel", ResolveAttr(resolver, publicId: null, systemId: "http://delegated.invalid/a.dtd"));
        Assert.Equal("pubdel", ResolveAttr(resolver, publicId: "-//DEL//DTD Item//EN", systemId: "http://unmapped.invalid/x.dtd"));
        Assert.Equal("pubpref", ResolveAttr(resolver, publicId: "-//PUB-PREF//DTD X//EN", systemId: "http://unmapped.invalid/y.dtd"));
        Assert.Equal("next", ResolveAttr(resolver, publicId: null, systemId: "urn:fallback:next"));

        // prefer="system" entry must NOT match when a systemId is present.
        Assert.Null(resolver.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: "-//SYS-PREF//DTD X//EN",
            systemId: "unmapped.dtd")));
        Assert.Throws<XmlCatalogException>(() => resolver.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: "-//SYS-PREF//DTD X//EN",
            systemId: "urn:unmapped:sys")));

        // Normalized public ID whitespace collapses properly (XML 1.0 PubidChar allows space/CR/LF, not tab).
        Assert.Equal("pubpref", ResolveAttr(resolver, publicId: "  -//PUB-PREF//DTD\n  X//EN  ", systemId: "unmapped.dtd"));
    }

    [Fact]
    public void FromCatalog_OverloadsAndResolverProperty_WorkDirectly()
    {
        byte[] catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <public publicId="-//STX//DTD Direct//EN" uri="direct.dtd"/>
            </catalog>
            """u8.ToArray();
        byte[] dtd = "<!ATTLIST r k CDATA \"direct\">"u8.ToArray();
        XmlCatalog catalog = XmlCatalog.Parse(catalogXml);
        ReadOnlyMemory<byte>? Lookup(string key) => string.Equals(key, "direct.dtd", StringComparison.Ordinal) ? (ReadOnlyMemory<byte>?)dtd : null;

        var directExternal = new CatalogExternalResourceResolver(catalog, Lookup);
        CatalogJailedDtdResolver wrapped = CatalogJailedDtdResolver.FromCatalog(directExternal);
        Assert.Same(directExternal, wrapped.Resolver);
        Assert.Equal("direct", ResolveAttr(wrapped, "-//STX//DTD Direct//EN", "http://example.invalid/direct.dtd"));

        CatalogJailedDtdResolver fromFunc = CatalogJailedDtdResolver.FromCatalog(catalog, Lookup, new XmlCatalogOptions { MaxEntries = 100 });
        Assert.Equal("direct", ResolveAttr(fromFunc, "-//STX//DTD Direct//EN", "http://example.invalid/direct.dtd"));

        string tempDir = Path.Combine(Path.GetTempPath(), "stx-dtd-fromcat-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllBytes(Path.Combine(tempDir, "direct.dtd"), dtd);
            CatalogJailedDtdResolver fromDir = CatalogJailedDtdResolver.FromCatalog(catalog, tempDir, redactFilePaths: true);
            Assert.Equal("direct", ResolveAttr(fromDir, "-//STX//DTD Direct//EN", "http://example.invalid/direct.dtd"));
            Assert.False(fromDir.Resolver.Resolver.IsVirtual);
            Assert.True(fromDir.Resolver.Resolver.Options.PrivacySafeDiagnostics);
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void CatalogFile_ResolvesInsideJailAndBlocksEscapesAndRedactsPaths()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "stx-dtd-jail-" + Guid.NewGuid().ToString("N"));
        string jailDir = Path.Combine(tempRoot, "jail");
        string siblingDir = Path.Combine(tempRoot, "jail2");
        try
        {
            Directory.CreateDirectory(Path.Combine(jailDir, "dtd"));
            Directory.CreateDirectory(siblingDir);

            File.WriteAllText(Path.Combine(jailDir, "dtd", "safe.dtd"), "<!ATTLIST root mode CDATA #FIXED \"jailed\">", Encoding.UTF8);
            File.WriteAllText(Path.Combine(siblingDir, "secret.dtd"), "<!ATTLIST root mode CDATA #FIXED \"escaped\">", Encoding.UTF8);
            File.WriteAllText(
                Path.Combine(jailDir, "catalog.xml"),
                """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <system systemId="urn:safe" uri="dtd/safe.dtd"/>
                  <system systemId="urn:symlink-file" uri="dtd/escape-file.dtd"/>
                  <system systemId="urn:symlink-dir" uri="linkdir/secret.dtd"/>
                  <system systemId="urn:traversal-sibling" uri="../jail2/secret.dtd"/>
                  <system systemId="urn:missing" uri="dtd/missing.dtd"/>
                </catalog>
                """,
                Encoding.UTF8);

            // Create symlinks pointing outside jail (into sibling prefix-collision dir "jail2").
            bool createdSymlinks = false;
            try
            {
                File.CreateSymbolicLink(
                    Path.Combine(jailDir, "dtd", "escape-file.dtd"),
                    Path.Combine(siblingDir, "secret.dtd"));
                Directory.CreateSymbolicLink(
                    Path.Combine(jailDir, "linkdir"),
                    siblingDir);
                createdSymlinks = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
                // Skip symlink assertions only on environments forbidding symlink creation.
            }

            CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromCatalogFile(jailDir, "catalog.xml", redactFilePaths: true);
            using (DtdInfosetDocument ok = DtdInfosetReader.Parse(
                "<!DOCTYPE root SYSTEM \"urn:safe\"><root/>",
                new DtdInfosetOptions { ExternalDtdResolver = resolver }))
            {
                Assert.Equal("jailed", ok.Document.RootElement.GetAttribute("mode"));
            }

            // Missing mapped file returns null (fails closed).
            Assert.Null(resolver.Resolve(new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:missing")));

            // Prefix-collision directory "jail2" must never satisfy jail "/jail".
            CatalogJailedDtdResolver unredacted = CatalogJailedDtdResolver.FromCatalogFile(jailDir, "catalog.xml", redactFilePaths: false);
            var traversalEx = Assert.Throws<XmlCatalogException>(() =>
                resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:traversal-sibling")));
            Assert.Equal(XmlCatalogFailureKind.PathTraversal, traversalEx.FailureKind);
            Assert.DoesNotContain(tempRoot, traversalEx.Message, StringComparison.Ordinal);

            var unredactedTraversalEx = Assert.Throws<XmlCatalogException>(() =>
                unredacted.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:traversal-sibling")));
            Assert.Equal(XmlCatalogFailureKind.PathTraversal, unredactedTraversalEx.FailureKind);
            Assert.Contains(tempRoot, unredactedTraversalEx.Message, StringComparison.Ordinal);
            Assert.Contains("jail2", unredactedTraversalEx.Message, StringComparison.Ordinal);

            if (createdSymlinks)
            {
                var fileEx = Assert.Throws<XmlCatalogException>(() =>
                    resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:symlink-file")));
                Assert.Equal(XmlCatalogFailureKind.SymlinkEscape, fileEx.FailureKind);
                Assert.DoesNotContain(tempRoot, fileEx.Message, StringComparison.Ordinal);

                var dirEx = Assert.Throws<XmlCatalogException>(() =>
                    resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:symlink-dir")));
                Assert.Equal(XmlCatalogFailureKind.SymlinkEscape, dirEx.FailureKind);
                Assert.DoesNotContain(tempRoot, dirEx.Message, StringComparison.Ordinal);

                var unredactedEx = Assert.Throws<XmlCatalogException>(() =>
                    unredacted.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:symlink-file")));
                Assert.Equal(XmlCatalogFailureKind.SymlinkEscape, unredactedEx.FailureKind);
                Assert.Contains(tempRoot, unredactedEx.Message, StringComparison.Ordinal);
                Assert.Contains("escape-file.dtd", unredactedEx.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("jail2", unredactedEx.Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Theory]
    [InlineData("http://example.invalid/evil.dtd")]
    [InlineData("https://example.invalid/evil.dtd")]
    [InlineData("ftp://example.invalid/evil.dtd")]
    [InlineData("data:text/xml,hello")]
    [InlineData("file:///etc/passwd")]
    [InlineData("..\\secret.dtd")]
    [InlineData("../secret.dtd")]
    [InlineData("sub/../../secret.dtd")]
    [InlineData("\\\\server\\share\\evil.dtd")]
    [InlineData("//server/share/evil.dtd")]
    [InlineData("/etc/passwd")]
    [InlineData("bad\0name.dtd")]
    public void UnmappedDangerousSystemIds_FailClosed(string systemId)
    {
        byte[] catalog = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8.ToArray();
        CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromInMemoryCatalog(
            catalog,
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal));

        Assert.Throws<XmlCatalogException>(() =>
            resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, systemId)));
    }

    [Fact]
    public void LeadingWhitespaceScheme_FailsClosed()
    {
        byte[] catalog = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8.ToArray();
        CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromInMemoryCatalog(
            catalog,
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal));

        var ex = Assert.Throws<XmlCatalogException>(() =>
            resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, " http://example.invalid/evil.dtd")));
        Assert.Equal(XmlCatalogFailureKind.NetworkSchemeProhibited, ex.FailureKind);
        Assert.DoesNotContain("example.invalid", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("evil.dtd", ex.Message, StringComparison.Ordinal);

        var fileEx = Assert.Throws<XmlCatalogException>(() =>
            resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "file:///host/secret/path.dtd")));
        Assert.Equal(XmlCatalogFailureKind.NetworkSchemeProhibited, fileEx.FailureKind);
        Assert.DoesNotContain("secret", fileEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("path.dtd", fileEx.Message, StringComparison.Ordinal);

        var credEx = Assert.Throws<XmlCatalogException>(() =>
            resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "https://user:pass@example.invalid/evil.dtd")));
        Assert.Equal(XmlCatalogFailureKind.NetworkSchemeProhibited, credEx.FailureKind);
        Assert.DoesNotContain("user:pass", credEx.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("example.invalid", credEx.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void FromCatalog_UnlinkedDelegatedMissingTarget_ReturnsNullInsteadOfSchemeError()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "stx-dtd-lazy-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(
                Path.Combine(tempDir, "del.xml"),
                """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <system systemId="http://delegated.invalid/missing.dtd" uri="dtd/missing.dtd"/>
                </catalog>
                """,
                Encoding.UTF8);

            // XmlCatalog.Parse without externalCatalogLoader leaves del.xml unlinked until resolution time.
            XmlCatalog unlinked = XmlCatalog.Parse(
                """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <delegateSystem systemIdStartString="http://delegated.invalid/" catalog="del.xml"/>
                </catalog>
                """u8);

            CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromCatalog(unlinked, tempDir, redactFilePaths: true);
            Assert.Null(resolver.Resolve(new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset,
                entityName: null,
                publicId: null,
                systemId: "http://delegated.invalid/missing.dtd")));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void FromCatalog_UnlinkedDelegatePublicAndNextCatalogMissingTarget_ReturnsNullInsteadOfSchemeError()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "stx-dtd-lazy-pub-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(
                Path.Combine(tempDir, "del-pub.xml"),
                """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <public publicId="-//DEL-PUB//DTD Missing//EN" uri="dtd/missing-del-pub.dtd"/>
                </catalog>
                """,
                Encoding.UTF8);
            File.WriteAllText(
                Path.Combine(tempDir, "next-pub.xml"),
                """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <public publicId="-//NEXT-PUB//DTD Missing//EN" uri="dtd/missing-next-pub.dtd"/>
                </catalog>
                """,
                Encoding.UTF8);

            // XmlCatalog.Parse without externalCatalogLoader leaves del-pub.xml and next-pub.xml unlinked.
            XmlCatalog unlinked = XmlCatalog.Parse(
                """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
                  <delegatePublic publicIdStartString="-//DEL-PUB//" catalog="del-pub.xml"/>
                  <nextCatalog catalog="next-pub.xml"/>
                </catalog>
                """u8);

            CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromCatalog(unlinked, tempDir, redactFilePaths: true);
            Assert.Null(resolver.Resolve(new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset,
                entityName: null,
                publicId: "-//DEL-PUB//DTD Missing//EN",
                systemId: "http://unmapped.invalid/missing.dtd")));
            Assert.Null(resolver.Resolve(new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset,
                entityName: null,
                publicId: "-//NEXT-PUB//DTD Missing//EN",
                systemId: "http://unmapped.invalid/missing.dtd")));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void DiamondSharedSubCatalog_CompilesWithoutCycle_AndDelegateSystemMissSuppressesDelegatePublic()
    {
        byte[] rootCatalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <delegateSystem systemIdStartString="http://shared.invalid/" catalog="shared.xml"/>
              <delegatePublic publicIdStartString="-//SHARED//" catalog="shared.xml"/>
            </catalog>
            """u8.ToArray();
        byte[] sharedCatalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <system systemId="http://shared.invalid/sys.dtd" uri="sys.dtd"/>
              <public publicId="-//SHARED//DTD Topic//EN" uri="topic.dtd"/>
            </catalog>
            """u8.ToArray();

        CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromInMemoryCatalog(
            rootCatalog,
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
            {
                ["shared.xml"] = sharedCatalog,
                ["sys.dtd"] = "<!ATTLIST r k CDATA \"shared-sys\">"u8.ToArray(),
                ["topic.dtd"] = "<!ATTLIST r k CDATA \"shared-pub\">"u8.ToArray(),
            });

        // Diamond sub-catalog resolves via both delegateSystem and delegatePublic without false cycle errors.
        Assert.Equal("shared-sys", ResolveAttr(resolver, publicId: null, "http://shared.invalid/sys.dtd"));
        Assert.Equal("shared-pub", ResolveAttr(resolver, "-//SHARED//DTD Topic//EN", "unmapped.dtd"));

        // Per OASIS XML Catalogs 1.1 §7.1.2, when a delegateSystem matches and misses, delegatePublic is suppressed.
        Assert.Null(resolver.Resolver.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: "-//SHARED//DTD Topic//EN",
            systemId: "http://shared.invalid/missing.dtd")));
        var suppressedEx = Assert.Throws<XmlCatalogException>(() => resolver.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: "-//SHARED//DTD Topic//EN",
            systemId: "http://shared.invalid/missing.dtd")));
        Assert.Equal(XmlCatalogFailureKind.NetworkSchemeProhibited, suppressedEx.FailureKind);
    }

    [Fact]
    public void MutuallyRecursiveDirectorySymlinks_ThrowXmlCatalogException()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "stx-dtd-symloop-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            File.WriteAllText(
                Path.Combine(tempRoot, "catalog.xml"),
                """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <system systemId="urn:loop" uri="a/file.dtd"/>
                </catalog>
                """,
                Encoding.UTF8);

            bool created = false;
            try
            {
                Directory.CreateSymbolicLink(Path.Combine(tempRoot, "a"), Path.Combine(tempRoot, "b", "sub"));
                Directory.CreateSymbolicLink(Path.Combine(tempRoot, "b"), Path.Combine(tempRoot, "a", "sub"));
                created = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or PlatformNotSupportedException)
            {
            }

            if (created)
            {
                CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromCatalogFile(tempRoot, "catalog.xml", redactFilePaths: true);
                var ex = Assert.Throws<XmlCatalogException>(() =>
                    resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:loop")));
                Assert.Equal(XmlCatalogFailureKind.SymlinkEscape, ex.FailureKind);
                Assert.DoesNotContain(tempRoot, ex.Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot))
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }

    [Fact]
    public void CyclicNextCatalogAndCatalogLimits_FailClosed()
    {
        byte[] catA = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <nextCatalog catalog="b.xml"/>
            </catalog>
            """u8.ToArray();
        byte[] catB = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <nextCatalog catalog="a.xml"/>
            </catalog>
            """u8.ToArray();

        var cycleEx = Assert.Throws<XmlCatalogException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                catA,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
                {
                    ["a.xml"] = catA,
                    ["b.xml"] = catB,
                }));
        Assert.Equal(XmlCatalogFailureKind.CyclicReference, cycleEx.FailureKind);

        // Catalog containing <!DOCTYPE> is rejected because catalogs are parsed with AllowDtd = false.
        byte[] dtdCatalog = "<!DOCTYPE catalog><catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8.ToArray();
        var dtdEx = Assert.Throws<XmlCatalogException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                dtdCatalog,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)));
        Assert.Equal(XmlCatalogFailureKind.DtdProhibited, dtdEx.FailureKind);

        // MaxCatalogBytes enforced.
        var bytesEx = Assert.Throws<XmlCatalogException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                catA,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal),
                new XmlCatalogOptions { MaxCatalogBytes = 10 }));
        Assert.Equal(XmlCatalogFailureKind.LimitExceeded, bytesEx.FailureKind);

        // MaxEntries enforced.
        byte[] twoEntries = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <system systemId="urn:1" uri="a.dtd"/>
              <system systemId="urn:2" uri="b.dtd"/>
            </catalog>
            """u8.ToArray();
        var entriesEx = Assert.Throws<XmlCatalogException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                twoEntries,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal),
                new XmlCatalogOptions { MaxEntries = 1 }));
        Assert.Equal(XmlCatalogFailureKind.LimitExceeded, entriesEx.FailureKind);

        // MaxNextCatalogDepth enforced.
        byte[] c0 = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><nextCatalog catalog=\"c1.xml\"/></catalog>"u8.ToArray();
        byte[] c1 = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><nextCatalog catalog=\"c2.xml\"/></catalog>"u8.ToArray();
        byte[] c2 = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8.ToArray();
        var nextDepthEx = Assert.Throws<XmlCatalogException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                c0,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
                {
                    ["c1.xml"] = c1,
                    ["c2.xml"] = c2,
                },
                new XmlCatalogOptions { MaxNextCatalogDepth = 1 }));
        Assert.Equal(XmlCatalogFailureKind.MaxNextCatalogDepthExceeded, nextDepthEx.FailureKind);

        // MaxDelegationDepth enforced.
        byte[] d0 = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><delegateSystem systemIdStartString=\"urn:\" catalog=\"d1.xml\"/></catalog>"u8.ToArray();
        byte[] d1 = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><delegateSystem systemIdStartString=\"urn:\" catalog=\"d2.xml\"/></catalog>"u8.ToArray();
        var delDepthEx = Assert.Throws<XmlCatalogException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                d0,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
                {
                    ["d1.xml"] = d1,
                    ["d2.xml"] = c2,
                },
                new XmlCatalogOptions { MaxDelegationDepth = 1 }));
        Assert.Equal(XmlCatalogFailureKind.MaxDelegationDepthExceeded, delDepthEx.FailureKind);
    }

    [Fact]
    public void FromDirectory_ExplicitMappingsDenyUnmapped_EscapeXmlChars_AndNullMappingsAllowSafeRelativeOnly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "stx-dtd-dir-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(Path.Combine(tempDir, "allowed.dtd"), "<!ATTLIST r v CDATA \"ok\">", Encoding.UTF8);
            File.WriteAllText(Path.Combine(tempDir, "other.dtd"), "<!ATTLIST r v CDATA \"other\">", Encoding.UTF8);

            CatalogJailedDtdResolver mapped = CatalogJailedDtdResolver.FromDirectory(
                tempDir,
                systemMappings:
                [
                    new KeyValuePair<string, string>("urn:allowed", "allowed.dtd"),
                    new KeyValuePair<string, string>("http://example.invalid/a?x=1&y=2", "allowed.dtd"),
                ]);
            Assert.Equal("ok", ResolveAttr(mapped, null, "urn:allowed"));
            Assert.NotNull(mapped.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "http://example.invalid/a?x=1&y=2")));
            Assert.Null(mapped.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "other.dtd")));

            // DefaultPrefer = XmlCatalogPrefer.System is honored when synthesizing catalog XML.
            CatalogJailedDtdResolver preferSystem = CatalogJailedDtdResolver.FromDirectory(
                tempDir,
                publicMappings: [new KeyValuePair<string, string>("-//SYS//DTD X//EN", "allowed.dtd")],
                options: new XmlCatalogOptions { DefaultPrefer = XmlCatalogPrefer.System });
            Assert.Null(preferSystem.Resolve(new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset,
                entityName: null,
                publicId: "-//SYS//DTD X//EN",
                systemId: "unmapped.dtd")));
            Assert.NotNull(preferSystem.Resolve(new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset,
                entityName: null,
                publicId: "-//SYS//DTD X//EN",
                systemId: string.Empty)));

            CatalogJailedDtdResolver direct = CatalogJailedDtdResolver.FromDirectory(tempDir);
            Assert.Equal("other", ResolveAttr(direct, null, "other.dtd"));
            Assert.Null(direct.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "missing.dtd")));
            Assert.Throws<XmlCatalogException>(() =>
                direct.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "../other.dtd")));
            Assert.Throws<XmlCatalogException>(() =>
                direct.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, " http://example.invalid/evil.dtd")));

            // Duplicate keys throw ArgumentException, matching FromInMemoryCatalog.
            Assert.Throws<ArgumentException>(() => CatalogJailedDtdResolver.FromDirectory(
                tempDir,
                systemMappings:
                [
                    new KeyValuePair<string, string>("urn:dup", "allowed.dtd"),
                    new KeyValuePair<string, string>("urn:dup", "other.dtd"),
                ]));
            Assert.Throws<ArgumentException>(() => CatalogJailedDtdResolver.FromDirectory(
                tempDir,
                publicMappings:
                [
                    new KeyValuePair<string, string>("-//A//B//EN", "allowed.dtd"),
                    new KeyValuePair<string, string>(" -//A//B//EN ", "other.dtd"),
                ]));
            Assert.Throws<ArgumentException>(() => CatalogJailedDtdResolver.FromInMemoryCatalog(
                "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
                {
                    ["a/b.dtd"] = "<!ATTLIST r v CDATA \"1\">"u8.ToArray(),
                    ["a\\b.dtd"] = "<!ATTLIST r v CDATA \"2\">"u8.ToArray(),
                }));
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Fact]
    public void FromInMemoryCatalog_FailsClosedOnMissingMappedTarget()
    {
        byte[] catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <system systemId="urn:mapped:present" uri="dtd/present.dtd"/>
              <system systemId="urn:mapped:missing" uri="dtd/missing.dtd"/>
              <system systemId="http://example.invalid/base/sub.dtd" uri="dtd/missing.dtd"/>
              <system systemId="sub.dtd" uri="dtd/present.dtd"/>
              <public publicId="-//STX//DTD Missing//EN" uri="dtd/missing-pub.dtd"/>
              <nextCatalog catalog="missing-next.xml"/>
            </catalog>
            """u8.ToArray();

        var resources = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["dtd/present.dtd"] = "<!ATTLIST r v CDATA \"ok\">"u8.ToArray(),
        };

        CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromInMemoryCatalog(catalogXml, resources);

        Assert.Equal("ok", ResolveAttr(resolver, publicId: null, systemId: "urn:mapped:present"));

        // Missing mapped system target must return MappedNotFound (not 0-byte Resolved).
        CatalogResolutionStatus sysStatus = resolver.Resolver.Resolver.ResolveExternalBytes(
            publicId: null,
            systemId: "urn:mapped:missing",
            out ReadOnlyMemory<byte> sysBytes,
            out string? sysResolved);
        Assert.Equal(CatalogResolutionStatus.MappedNotFound, sysStatus);
        Assert.True(sysBytes.IsEmpty);
        Assert.Null(sysResolved);

        // Missing mapped public target must also return MappedNotFound.
        CatalogResolutionStatus pubStatus = resolver.Resolver.Resolver.ResolveExternalBytes(
            publicId: "-//STX//DTD Missing//EN",
            systemId: "urn:unmapped:sys",
            out ReadOnlyMemory<byte> pubBytes,
            out string? pubResolved);
        Assert.Equal(CatalogResolutionStatus.MappedNotFound, pubStatus);
        Assert.True(pubBytes.IsEmpty);
        Assert.Null(pubResolved);

        // High-level Resolve returns null (and does not fall back to raw request.SystemId on MappedNotFound).
        Assert.Null(resolver.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: null,
            systemId: "urn:mapped:missing")));
        Assert.Null(resolver.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: null,
            systemId: "sub.dtd",
            baseUri: "http://example.invalid/base/doc.xml")));

        // Direct ResolveResource throws ResourceNotFound instead of returning empty bytes.
        XmlCatalogException ex = Assert.Throws<XmlCatalogException>(() =>
            resolver.Resolver.Resolver.ResolveResource("dtd/missing.dtd"));
        Assert.Equal(XmlCatalogFailureKind.ResourceNotFound, ex.FailureKind);
    }

    private static string? ResolveAttr(CatalogJailedDtdResolver resolver, string? publicId, string systemId)
    {
        string doctype = publicId is null
            ? $"<!DOCTYPE r SYSTEM \"{systemId}\">"
            : $"<!DOCTYPE r PUBLIC \"{publicId}\" \"{systemId}\">";
        using DtdInfosetDocument doc = DtdInfosetReader.Parse(
            doctype + "<r/>",
            new DtdInfosetOptions { ExternalDtdResolver = resolver });
        return doc.Document.RootElement.GetAttribute("k") ?? doc.Document.RootElement.GetAttribute("v");
    }
}
