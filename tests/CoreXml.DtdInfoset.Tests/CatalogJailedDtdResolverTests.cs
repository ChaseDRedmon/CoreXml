using System.Text;
using CoreXml;
using CoreXml.Catalogs;
using CoreXml.DtdInfoset;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.DtdInfoset.Tests;

public sealed class CatalogJailedDtdResolverTests
{
    [Test]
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

        ResolveAttr(resolver, publicId: null, systemId: "urn:exact:sys").ShouldBe("exact");
        ResolveAttr(resolver, publicId: null, systemId: "http://example.invalid/dita/v1.3/t.dtd").ShouldBe("dita13");
        ResolveAttr(resolver, publicId: null, systemId: "http://example.invalid/dita/t.dtd").ShouldBe("dita");
        ResolveAttr(resolver, publicId: null, systemId: "http://delegated.invalid/a.dtd").ShouldBe("sysdel");
        ResolveAttr(resolver, publicId: "-//DEL//DTD Item//EN", systemId: "http://unmapped.invalid/x.dtd").ShouldBe("pubdel");
        ResolveAttr(resolver, publicId: "-//PUB-PREF//DTD X//EN", systemId: "http://unmapped.invalid/y.dtd").ShouldBe("pubpref");
        ResolveAttr(resolver, publicId: null, systemId: "urn:fallback:next").ShouldBe("next");

        // prefer="system" entry must NOT match when a systemId is present.
        resolver.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: "-//SYS-PREF//DTD X//EN",
            systemId: "unmapped.dtd")).ShouldBeNull();
        ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => resolver.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: "-//SYS-PREF//DTD X//EN",
            systemId: "urn:unmapped:sys")));

        // Normalized public ID whitespace collapses properly (XML 1.0 PubidChar allows space/CR/LF, not tab).
        ResolveAttr(resolver, publicId: "  -//PUB-PREF//DTD\n  X//EN  ", systemId: "unmapped.dtd").ShouldBe("pubpref");
    }

    [Test]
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
        wrapped.Resolver.ShouldBeSameAs(directExternal);
        ResolveAttr(wrapped, "-//STX//DTD Direct//EN", "http://example.invalid/direct.dtd").ShouldBe("direct");

        CatalogJailedDtdResolver fromFunc = CatalogJailedDtdResolver.FromCatalog(catalog, Lookup, new XmlCatalogOptions { MaxEntries = 100 });
        ResolveAttr(fromFunc, "-//STX//DTD Direct//EN", "http://example.invalid/direct.dtd").ShouldBe("direct");

        string tempDir = Path.Combine(Path.GetTempPath(), "stx-dtd-fromcat-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllBytes(Path.Combine(tempDir, "direct.dtd"), dtd);
            CatalogJailedDtdResolver fromDir = CatalogJailedDtdResolver.FromCatalog(catalog, tempDir, redactFilePaths: true);
            ResolveAttr(fromDir, "-//STX//DTD Direct//EN", "http://example.invalid/direct.dtd").ShouldBe("direct");
            fromDir.Resolver.Resolver.IsVirtual.ShouldBeFalse();
            fromDir.Resolver.Resolver.Options.PrivacySafeDiagnostics.ShouldBeTrue();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Test]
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
                ok.Document.RootElement.GetAttribute("mode").ShouldBe("jailed");
            }

            // Missing mapped file returns null (fails closed).
            resolver.Resolve(new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:missing")).ShouldBeNull();

            // Prefix-collision directory "jail2" must never satisfy jail "/jail".
            CatalogJailedDtdResolver unredacted = CatalogJailedDtdResolver.FromCatalogFile(jailDir, "catalog.xml", redactFilePaths: false);
            var traversalEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:traversal-sibling")));
            traversalEx.FailureKind.ShouldBe(XmlCatalogFailureKind.PathTraversal);
            traversalEx.Message.ShouldNotContain(tempRoot,Shouldly.Case.Sensitive);

            var unredactedTraversalEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                unredacted.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:traversal-sibling")));
            unredactedTraversalEx.FailureKind.ShouldBe(XmlCatalogFailureKind.PathTraversal);
            unredactedTraversalEx.Message.ShouldContain(tempRoot,Shouldly.Case.Sensitive);
            unredactedTraversalEx.Message.ShouldContain("jail2",Shouldly.Case.Sensitive);

            if (createdSymlinks)
            {
                var fileEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                    resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:symlink-file")));
                fileEx.FailureKind.ShouldBe(XmlCatalogFailureKind.SymlinkEscape);
                fileEx.Message.ShouldNotContain(tempRoot,Shouldly.Case.Sensitive);

                var dirEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                    resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:symlink-dir")));
                dirEx.FailureKind.ShouldBe(XmlCatalogFailureKind.SymlinkEscape);
                dirEx.Message.ShouldNotContain(tempRoot,Shouldly.Case.Sensitive);

                var unredactedEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                    unredacted.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:symlink-file")));
                unredactedEx.FailureKind.ShouldBe(XmlCatalogFailureKind.SymlinkEscape);
                unredactedEx.Message.ShouldContain(tempRoot,Shouldly.Case.Sensitive);
                unredactedEx.Message.ShouldContain("escape-file.dtd",Shouldly.Case.Sensitive);
                unredactedEx.Message.ShouldNotContain("jail2",Shouldly.Case.Sensitive);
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
    [TestCase("http://example.invalid/evil.dtd")]
    [TestCase("https://example.invalid/evil.dtd")]
    [TestCase("ftp://example.invalid/evil.dtd")]
    [TestCase("data:text/xml,hello")]
    [TestCase("file:///etc/passwd")]
    [TestCase("..\\secret.dtd")]
    [TestCase("../secret.dtd")]
    [TestCase("sub/../../secret.dtd")]
    [TestCase("\\\\server\\share\\evil.dtd")]
    [TestCase("//server/share/evil.dtd")]
    [TestCase("/etc/passwd")]
    [TestCase("bad\0name.dtd")]
    public void UnmappedDangerousSystemIds_FailClosed(string systemId)
    {
        byte[] catalog = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8.ToArray();
        CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromInMemoryCatalog(
            catalog,
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal));

        ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, systemId)));
    }

    [Test]
    public void LeadingWhitespaceScheme_FailsClosed()
    {
        byte[] catalog = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8.ToArray();
        CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromInMemoryCatalog(
            catalog,
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal));

        var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, " http://example.invalid/evil.dtd")));
        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);
        ex.Message.ShouldNotContain("example.invalid",Shouldly.Case.Sensitive);
        ex.Message.ShouldNotContain("evil.dtd",Shouldly.Case.Sensitive);

        var fileEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "file:///host/secret/path.dtd")));
        fileEx.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);
        fileEx.Message.ShouldNotContain("secret",Shouldly.Case.Sensitive);
        fileEx.Message.ShouldNotContain("path.dtd",Shouldly.Case.Sensitive);

        var credEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "https://user:pass@example.invalid/evil.dtd")));
        credEx.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);
        credEx.Message.ShouldNotContain("user:pass",Shouldly.Case.Sensitive);
        credEx.Message.ShouldNotContain("example.invalid",Shouldly.Case.Sensitive);
    }

    [Test]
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
            resolver.Resolve(new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset,
                entityName: null,
                publicId: null,
                systemId: "http://delegated.invalid/missing.dtd")).ShouldBeNull();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Test]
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
            resolver.Resolve(new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset,
                entityName: null,
                publicId: "-//DEL-PUB//DTD Missing//EN",
                systemId: "http://unmapped.invalid/missing.dtd")).ShouldBeNull();
            resolver.Resolve(new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset,
                entityName: null,
                publicId: "-//NEXT-PUB//DTD Missing//EN",
                systemId: "http://unmapped.invalid/missing.dtd")).ShouldBeNull();
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }

    [Test]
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
        ResolveAttr(resolver, publicId: null, "http://shared.invalid/sys.dtd").ShouldBe("shared-sys");
        ResolveAttr(resolver, "-//SHARED//DTD Topic//EN", "unmapped.dtd").ShouldBe("shared-pub");

        // Per OASIS XML Catalogs 1.1 §7.1.2, when a delegateSystem matches and misses, delegatePublic is suppressed.
        resolver.Resolver.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: "-//SHARED//DTD Topic//EN",
            systemId: "http://shared.invalid/missing.dtd")).ShouldBeNull();
        var suppressedEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => resolver.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: "-//SHARED//DTD Topic//EN",
            systemId: "http://shared.invalid/missing.dtd")));
        suppressedEx.FailureKind.ShouldBe(XmlCatalogFailureKind.NetworkSchemeProhibited);
    }

    [Test]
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
                var ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                    resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:loop")));
                ex.FailureKind.ShouldBe(XmlCatalogFailureKind.SymlinkEscape);
                ex.Message.ShouldNotContain(tempRoot,Shouldly.Case.Sensitive);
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

    [Test]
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

        var cycleEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                catA,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
                {
                    ["a.xml"] = catA,
                    ["b.xml"] = catB,
                }));
        cycleEx.FailureKind.ShouldBe(XmlCatalogFailureKind.CyclicReference);

        // Catalog containing <!DOCTYPE> is rejected because catalogs are parsed with AllowDtd = false.
        byte[] dtdCatalog = "<!DOCTYPE catalog><catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8.ToArray();
        var dtdEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                dtdCatalog,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)));
        dtdEx.FailureKind.ShouldBe(XmlCatalogFailureKind.DtdProhibited);

        // MaxCatalogBytes enforced.
        var bytesEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                catA,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal),
                new XmlCatalogOptions { MaxCatalogBytes = 10 }));
        bytesEx.FailureKind.ShouldBe(XmlCatalogFailureKind.LimitExceeded);

        // MaxEntries enforced.
        byte[] twoEntries = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <system systemId="urn:1" uri="a.dtd"/>
              <system systemId="urn:2" uri="b.dtd"/>
            </catalog>
            """u8.ToArray();
        var entriesEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                twoEntries,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal),
                new XmlCatalogOptions { MaxEntries = 1 }));
        entriesEx.FailureKind.ShouldBe(XmlCatalogFailureKind.LimitExceeded);

        // MaxNextCatalogDepth enforced.
        byte[] c0 = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><nextCatalog catalog=\"c1.xml\"/></catalog>"u8.ToArray();
        byte[] c1 = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><nextCatalog catalog=\"c2.xml\"/></catalog>"u8.ToArray();
        byte[] c2 = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8.ToArray();
        var nextDepthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                c0,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
                {
                    ["c1.xml"] = c1,
                    ["c2.xml"] = c2,
                },
                new XmlCatalogOptions { MaxNextCatalogDepth = 1 }));
        nextDepthEx.FailureKind.ShouldBe(XmlCatalogFailureKind.MaxNextCatalogDepthExceeded);

        // MaxDelegationDepth enforced.
        byte[] d0 = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><delegateSystem systemIdStartString=\"urn:\" catalog=\"d1.xml\"/></catalog>"u8.ToArray();
        byte[] d1 = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><delegateSystem systemIdStartString=\"urn:\" catalog=\"d2.xml\"/></catalog>"u8.ToArray();
        var delDepthEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                d0,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
                {
                    ["d1.xml"] = d1,
                    ["d2.xml"] = c2,
                },
                new XmlCatalogOptions { MaxDelegationDepth = 1 }));
        delDepthEx.FailureKind.ShouldBe(XmlCatalogFailureKind.MaxDelegationDepthExceeded);
    }

    [Test]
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
            ResolveAttr(mapped, null, "urn:allowed").ShouldBe("ok");
            mapped.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "http://example.invalid/a?x=1&y=2")).ShouldNotBeNull();
            mapped.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "other.dtd")).ShouldBeNull();

            // DefaultPrefer = XmlCatalogPrefer.System is honored when synthesizing catalog XML.
            CatalogJailedDtdResolver preferSystem = CatalogJailedDtdResolver.FromDirectory(
                tempDir,
                publicMappings: [new KeyValuePair<string, string>("-//SYS//DTD X//EN", "allowed.dtd")],
                options: new XmlCatalogOptions { DefaultPrefer = XmlCatalogPrefer.System });
            preferSystem.Resolve(new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset,
                entityName: null,
                publicId: "-//SYS//DTD X//EN",
                systemId: "unmapped.dtd")).ShouldBeNull();
            preferSystem.Resolve(new XmlExternalResourceRequest(
                XmlExternalResourceKind.ExternalDtdSubset,
                entityName: null,
                publicId: "-//SYS//DTD X//EN",
                systemId: string.Empty)).ShouldNotBeNull();

            CatalogJailedDtdResolver direct = CatalogJailedDtdResolver.FromDirectory(tempDir);
            ResolveAttr(direct, null, "other.dtd").ShouldBe("other");
            direct.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "missing.dtd")).ShouldBeNull();
            ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                direct.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "../other.dtd")));
            ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
                direct.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, " http://example.invalid/evil.dtd")));

            // Duplicate keys throw ArgumentException, matching FromInMemoryCatalog.
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => CatalogJailedDtdResolver.FromDirectory(
                tempDir,
                systemMappings:
                [
                    new KeyValuePair<string, string>("urn:dup", "allowed.dtd"),
                    new KeyValuePair<string, string>("urn:dup", "other.dtd"),
                ]));
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => CatalogJailedDtdResolver.FromDirectory(
                tempDir,
                publicMappings:
                [
                    new KeyValuePair<string, string>("-//A//B//EN", "allowed.dtd"),
                    new KeyValuePair<string, string>(" -//A//B//EN ", "other.dtd"),
                ]));
            ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => CatalogJailedDtdResolver.FromInMemoryCatalog(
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

    [Test]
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

        ResolveAttr(resolver, publicId: null, systemId: "urn:mapped:present").ShouldBe("ok");

        // Missing mapped system target must return MappedNotFound (not 0-byte Resolved).
        CatalogResolutionStatus sysStatus = resolver.Resolver.Resolver.ResolveExternalBytes(
            publicId: null,
            systemId: "urn:mapped:missing",
            out ReadOnlyMemory<byte> sysBytes,
            out string? sysResolved);
        sysStatus.ShouldBe(CatalogResolutionStatus.MappedNotFound);
        sysBytes.IsEmpty.ShouldBeTrue();
        sysResolved.ShouldBeNull();

        // Missing mapped public target must also return MappedNotFound.
        CatalogResolutionStatus pubStatus = resolver.Resolver.Resolver.ResolveExternalBytes(
            publicId: "-//STX//DTD Missing//EN",
            systemId: "urn:unmapped:sys",
            out ReadOnlyMemory<byte> pubBytes,
            out string? pubResolved);
        pubStatus.ShouldBe(CatalogResolutionStatus.MappedNotFound);
        pubBytes.IsEmpty.ShouldBeTrue();
        pubResolved.ShouldBeNull();

        // High-level Resolve returns null (and does not fall back to raw request.SystemId on MappedNotFound).
        resolver.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: null,
            systemId: "urn:mapped:missing")).ShouldBeNull();
        resolver.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: null,
            systemId: "sub.dtd",
            baseUri: "http://example.invalid/base/doc.xml")).ShouldBeNull();

        // Direct ResolveResource throws ResourceNotFound instead of returning empty bytes.
        XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            resolver.Resolver.Resolver.ResolveResource("dtd/missing.dtd"));
        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.ResourceNotFound);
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
