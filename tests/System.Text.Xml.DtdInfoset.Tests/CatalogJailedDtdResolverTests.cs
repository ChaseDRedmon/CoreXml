using System.Text;
using System.Text.Xml;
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
              <group prefer="system" xml:base="grouped">
                <public publicId="-//SYS-PREF//DTD X//EN" uri="should-not-match-with-sys.dtd"/>
              </group>
              <group prefer="public" xml:base="grouped">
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
        Assert.Throws<XmlProcessingException>(() => resolver.Resolve(new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: "-//SYS-PREF//DTD X//EN",
            systemId: "urn:unmapped:sys")));

        // Normalized public ID whitespace collapses properly (XML 1.0 PubidChar allows space/CR/LF, not tab).
        Assert.Equal("pubpref", ResolveAttr(resolver, publicId: "  -//PUB-PREF//DTD\n  X//EN  ", systemId: "unmapped.dtd"));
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
            if (createdSymlinks)
            {
                var fileEx = Assert.Throws<XmlProcessingException>(() =>
                    resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:symlink-file")));
                Assert.DoesNotContain(tempRoot, fileEx.Message, StringComparison.Ordinal);

                var dirEx = Assert.Throws<XmlProcessingException>(() =>
                    resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:symlink-dir")));
                Assert.DoesNotContain(tempRoot, dirEx.Message, StringComparison.Ordinal);

                var unredactedEx = Assert.Throws<XmlProcessingException>(() =>
                    unredacted.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:symlink-file")));
                Assert.Contains("jail2", unredactedEx.Message, StringComparison.Ordinal);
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

        Assert.Throws<XmlProcessingException>(() =>
            resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, systemId)));
    }

    [Fact]
    public void LeadingWhitespaceScheme_FailsClosed()
    {
        byte[] catalog = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8.ToArray();
        CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromInMemoryCatalog(
            catalog,
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal));

        Assert.Throws<XmlProcessingException>(() =>
            resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, " http://example.invalid/evil.dtd")));
    }

    [Fact]
    public void SharedSubCatalog_DelegateSystemMiss_StillAllowsDelegatePublicMatch()
    {
        byte[] rootCatalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <delegateSystem systemIdStartString="http://shared.invalid/" catalog="shared.xml"/>
              <delegatePublic publicIdStartString="-//SHARED//" catalog="shared.xml"/>
            </catalog>
            """u8.ToArray();
        byte[] sharedCatalog = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <public publicId="-//SHARED//DTD Topic//EN" uri="topic.dtd"/>
            </catalog>
            """u8.ToArray();

        CatalogJailedDtdResolver resolver = CatalogJailedDtdResolver.FromInMemoryCatalog(
            rootCatalog,
            new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
            {
                ["shared.xml"] = sharedCatalog,
                ["topic.dtd"] = "<!ATTLIST r k CDATA \"shared-hit\">"u8.ToArray(),
            });

        Assert.Equal("shared-hit", ResolveAttr(resolver, "-//SHARED//DTD Topic//EN", "http://shared.invalid/missing.dtd"));
    }

    [Fact]
    public void MutuallyRecursiveDirectorySymlinks_ThrowXmlProcessingException()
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
                var ex = Assert.Throws<XmlProcessingException>(() =>
                    resolver.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "urn:loop")));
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

        Assert.Throws<XmlProcessingException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                catA,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
                {
                    ["a.xml"] = catA,
                    ["b.xml"] = catB,
                }));

        // Catalog containing <!DOCTYPE> is rejected because catalogs are parsed with AllowDtd = false.
        byte[] dtdCatalog = "<!DOCTYPE catalog><catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8.ToArray();
        Assert.Throws<XmlProcessingException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                dtdCatalog,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)));

        // MaxCatalogBytes enforced.
        Assert.Throws<XmlProcessingException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                catA,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal),
                new DtdCatalogLimits { MaxCatalogBytes = 10 }));

        // MaxCatalogEntries enforced.
        byte[] twoEntries = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <system systemId="urn:1" uri="a.dtd"/>
              <system systemId="urn:2" uri="b.dtd"/>
            </catalog>
            """u8.ToArray();
        Assert.Throws<XmlProcessingException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                twoEntries,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal),
                new DtdCatalogLimits { MaxCatalogEntries = 1 }));

        // MaxCatalogDepth enforced.
        byte[] c0 = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><nextCatalog catalog=\"c1.xml\"/></catalog>"u8.ToArray();
        byte[] c1 = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><nextCatalog catalog=\"c2.xml\"/></catalog>"u8.ToArray();
        byte[] c2 = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"u8.ToArray();
        Assert.Throws<XmlProcessingException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                c0,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
                {
                    ["c1.xml"] = c1,
                    ["c2.xml"] = c2,
                },
                new DtdCatalogLimits { MaxCatalogDepth = 1 }));

        // MaxCatalogDocuments enforced.
        Assert.Throws<XmlProcessingException>(() =>
            CatalogJailedDtdResolver.FromInMemoryCatalog(
                c0,
                new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
                {
                    ["c1.xml"] = c1,
                    ["c2.xml"] = c2,
                },
                new DtdCatalogLimits { MaxCatalogDocuments = 2 }));
    }

    [Fact]
    public void FromDirectory_ExplicitMappingsDenyUnmapped_AndNullMappingsAllowSafeRelativeOnly()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "stx-dtd-dir-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempDir);
            File.WriteAllText(Path.Combine(tempDir, "allowed.dtd"), "<!ATTLIST r v CDATA \"ok\">", Encoding.UTF8);
            File.WriteAllText(Path.Combine(tempDir, "other.dtd"), "<!ATTLIST r v CDATA \"other\">", Encoding.UTF8);

            CatalogJailedDtdResolver mapped = CatalogJailedDtdResolver.FromDirectory(
                tempDir,
                systemMappings: [new KeyValuePair<string, string>("urn:allowed", "allowed.dtd")]);
            Assert.Equal("ok", ResolveAttr(mapped, null, "urn:allowed"));
            Assert.Null(mapped.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "other.dtd")));

            CatalogJailedDtdResolver direct = CatalogJailedDtdResolver.FromDirectory(tempDir);
            Assert.Equal("other", ResolveAttr(direct, null, "other.dtd"));
            Assert.Throws<XmlProcessingException>(() =>
                direct.Resolve(new XmlExternalResourceRequest(XmlExternalResourceKind.ExternalDtdSubset, null, null, "../other.dtd")));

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
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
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
