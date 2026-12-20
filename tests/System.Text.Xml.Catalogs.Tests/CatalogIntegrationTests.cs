using System.Text;
using System.Text.Xml;
using System.Text.Xml.Catalogs;
using System.Text.Xml.Schema;
using System.Text.Xml.XInclude;
using Xunit;

namespace SystemTextXml.Catalogs.Tests;

public sealed class CatalogIntegrationTests
{
    [Fact]
    public void OfflineMultiNamespaceXsd10_ViaCatalogSchemaResolver_Filesystem()
    {
        string tempDir = CreateTempDir();
        try
        {
            string schemasDir = Path.Combine(tempDir, "schemas");
            Directory.CreateDirectory(schemasDir);

            File.WriteAllText(Path.Combine(tempDir, "catalog.xml"), """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
                  <rewriteURI uriStartString="http://example.invalid/schemas/" rewritePrefix="schemas/"/>
                  <nextCatalog catalog="schemas/sub-catalog.xml"/>
                </catalog>
                """);

            File.WriteAllText(Path.Combine(schemasDir, "sub-catalog.xml"), """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="http://example.invalid/ext/address" uri="address.xsd"/>
                </catalog>
                """);

            File.WriteAllText(Path.Combine(schemasDir, "common.xsd"), """
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:test:common" elementFormDefault="qualified">
                  <xs:simpleType name="SkuCode">
                    <xs:restriction base="xs:string">
                      <xs:pattern value="[A-Z]{2}-[0-9]{3}"/>
                    </xs:restriction>
                  </xs:simpleType>
                </xs:schema>
                """);

            File.WriteAllText(Path.Combine(schemasDir, "address.xsd"), """
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema" targetNamespace="urn:test:address" elementFormDefault="qualified">
                  <xs:complexType name="AddressType">
                    <xs:sequence>
                      <xs:element name="city" type="xs:string"/>
                    </xs:sequence>
                  </xs:complexType>
                </xs:schema>
                """);

            const string orderXsd = """
                <xs:schema xmlns:xs="http://www.w3.org/2001/XMLSchema"
                           xmlns:c="urn:test:common"
                           xmlns:a="urn:test:address"
                           targetNamespace="urn:test:order"
                           elementFormDefault="qualified">
                  <xs:import namespace="urn:test:common" schemaLocation="http://example.invalid/schemas/common.xsd"/>
                  <xs:import namespace="http://example.invalid/ext/address"/>
                  <xs:element name="order">
                    <xs:complexType>
                      <xs:sequence>
                        <xs:element name="sku" type="c:SkuCode"/>
                        <xs:element name="shipTo" type="a:AddressType"/>
                      </xs:sequence>
                    </xs:complexType>
                  </xs:element>
                </xs:schema>
                """;

            XmlCatalog catalog = XmlCatalog.LoadFromDirectory(tempDir);
            var schemaResolver = new CatalogSchemaResolver(catalog, tempDir);
            var schemaSet = new XmlSchemaSet();
            schemaSet.Add("urn:test:order", orderXsd);

            XmlCompiledSchema compiled = schemaSet.Compile(new XmlSchemaCompilationOptions
            {
                Resolver = schemaResolver,
            });

            const string validDoc = """
                <order xmlns="urn:test:order" xmlns:a="urn:test:address">
                  <sku>AB-123</sku>
                  <shipTo><a:city>Seattle</a:city></shipTo>
                </order>
                """;
            const string invalidDoc = """
                <order xmlns="urn:test:order" xmlns:a="urn:test:address">
                  <sku>bad</sku>
                  <shipTo><a:city>Seattle</a:city></shipTo>
                </order>
                """;

            Assert.True(compiled.Validate(validDoc).IsValid);
            Assert.False(compiled.Validate(invalidDoc).IsValid);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void OfflineXInclude_ViaCatalogIncludeResolver()
    {
        const string catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://example.invalid/fragments/greeting.xml" uri="fragments/greeting.xml"/>
            </catalog>
            """;

        var virtualFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["fragments/greeting.xml"] = Encoding.UTF8.GetBytes("<greeting>hello catalog</greeting>"),
        };

        XmlCatalog catalog = XmlCatalog.Parse(catalogXml);
        var includeResolver = new CatalogIncludeResolver(catalog, key => virtualFiles.TryGetValue(key, out ReadOnlyMemory<byte> b) ? b : null);

        const string rootXml = """
            <doc xmlns:xi="http://www.w3.org/2001/XInclude">
              <xi:include href="http://example.invalid/fragments/greeting.xml"/>
              <xi:include href="http://example.invalid/fragments/missing.xml"><xi:fallback><fallback/></xi:fallback></xi:include>
            </doc>
            """;

        string output = XmlIncludeProcessor.Process(rootXml, new XmlIncludeOptions
        {
            Resolver = includeResolver,
        });

        Assert.Contains("hello catalog", output, StringComparison.Ordinal);
        Assert.Contains("<fallback", output, StringComparison.Ordinal);
    }

    [Fact]
    public void BoundedExternalDtd_ViaCatalogExternalResourceResolver()
    {
        const string catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <public publicId="-//Test//Entity DTD//EN" uri="dtd/entities.dtd"/>
            </catalog>
            """;

        var virtualFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["dtd/entities.dtd"] = Encoding.UTF8.GetBytes("<!ENTITY greeting 'Hello from catalog DTD'>"),
        };

        XmlCatalog catalog = XmlCatalog.Parse(catalogXml);
        var dtdResolver = new CatalogExternalResourceResolver(catalog, key => virtualFiles.TryGetValue(key, out ReadOnlyMemory<byte> b) ? b : null);

        const string xml = """
            <!DOCTYPE doc PUBLIC "-//Test//Entity DTD//EN" "http://example.invalid/remote.dtd">
            <doc>&greeting;</doc>
            """;

        var options = new XmlSerializerOptions
        {
            AllowDtd = true,
            ExternalDtdResolver = dtdResolver,
        };

        var sb = new StringBuilder();
        using (CoreXmlReader reader = options.CreateReader(new StringReader(xml)))
        {
            while (reader.Read())
            {
                if (reader.NodeType == CoreXmlNodeType.Text)
                    sb.Append(reader.Value);
            }
        }

        Assert.Equal("Hello from catalog DTD", sb.ToString());
    }

    [Fact]
    public void CatalogExternalResourceResolver_EmptySystemId_DoesNotSuppressPreferSystemPublicEntry()
    {
        const string catalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="system">
              <public publicId="-//Test//SysPref DTD//EN" uri="dtd/syspref.dtd"/>
            </catalog>
            """;

        var virtualFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["dtd/syspref.dtd"] = Encoding.UTF8.GetBytes("<!ENTITY ok 'yes'>"),
        };

        XmlCatalog catalog = XmlCatalog.Parse(catalogXml);
        var dtdResolver = new CatalogExternalResourceResolver(catalog, key => virtualFiles.TryGetValue(key, out ReadOnlyMemory<byte> b) ? b : null);

        var request = new XmlExternalResourceRequest(
            XmlExternalResourceKind.ExternalDtdSubset,
            entityName: null,
            publicId: "-//Test//SysPref DTD//EN",
            systemId: string.Empty,
            baseUri: "http://example.invalid/doc.xml");

        using XmlExternalResource? resolved = dtdResolver.Resolve(request);
        Assert.NotNull(resolved);
        Assert.Equal("dtd/syspref.dtd", resolved.ResolvedUri);
    }

    [Fact]
    public void ResolveUriBytes_And_ResolveSystemBytes_Classify_Unlinked_Delegate_And_NextCatalog_Virtual()
    {
        const string rootCatalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <delegateURI uriStartString="http://delegated.invalid/uri/" catalog="sub/delegate-uri.xml"/>
              <delegateSystem systemIdStartString="http://delegated.invalid/sys/" catalog="sub/delegate-sys.xml"/>
              <nextCatalog catalog="sub/next.xml"/>
            </catalog>
            """;
        const string delegateUriXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="http://delegated.invalid/uri/ok.xsd" uri="../schemas/ok.xsd"/>
              <uri name="http://delegated.invalid/uri/missing.xsd" uri="../schemas/missing-uri.xsd"/>
            </catalog>
            """;
        const string delegateSysXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <system systemId="http://delegated.invalid/sys/ok.xsd" uri="../schemas/ok.xsd"/>
              <system systemId="http://delegated.invalid/sys/missing.xsd" uri="../schemas/missing-sys.xsd"/>
            </catalog>
            """;
        const string nextCatalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <uri name="urn:test:next:ok" uri="../schemas/ok.xsd"/>
              <uri name="urn:test:next:missing" uri="../schemas/missing-next.xsd"/>
              <uri name="http://next.invalid/missing.xsd" uri="../schemas/missing-next-http.xsd"/>
              <system systemId="urn:test:next:sys:missing" uri="../schemas/missing-next-sys.xsd"/>
            </catalog>
            """;

        byte[] okBytes = Encoding.UTF8.GetBytes("<xs:schema xmlns:xs='http://www.w3.org/2001/XMLSchema'/>");
        var virtualFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["sub/delegate-uri.xml"] = Encoding.UTF8.GetBytes(delegateUriXml),
            ["sub/delegate-sys.xml"] = Encoding.UTF8.GetBytes(delegateSysXml),
            ["sub/next.xml"] = Encoding.UTF8.GetBytes(nextCatalogXml),
            ["schemas/ok.xsd"] = okBytes,
        };

        int schemaFetchCount = 0;
        XmlCatalog root = XmlCatalog.Parse(rootCatalogXml);
        var resolver = new CatalogRestrictedResolver(
            root,
            key =>
            {
                if (key.StartsWith("schemas/", StringComparison.Ordinal))
                    schemaFetchCount++;
                return virtualFiles.TryGetValue(key, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null;
            });

        // Empty inputs
        Assert.Equal(CatalogResolutionStatus.NotMapped, resolver.ResolveUriBytes(string.Empty, out ReadOnlyMemory<byte> emptyBytes, out string? emptyResolved));
        Assert.True(emptyBytes.IsEmpty);
        Assert.Null(emptyResolved);
        Assert.Equal(CatalogResolutionStatus.NotMapped, resolver.ResolveSystemBytes(string.Empty, out emptyBytes, out emptyResolved));
        Assert.True(emptyBytes.IsEmpty);
        Assert.Null(emptyResolved);

        // Valid via delegateURI (single fetch)
        schemaFetchCount = 0;
        Assert.Equal(CatalogResolutionStatus.Resolved, resolver.ResolveUriBytes("http://delegated.invalid/uri/ok.xsd", out ReadOnlyMemory<byte> bytes, out string? resolved));
        Assert.Equal(1, schemaFetchCount);
        Assert.Equal(okBytes, bytes.ToArray());
        Assert.Equal("schemas/ok.xsd", resolved);
        Assert.True(resolver.TryResolveUriBytes("http://delegated.invalid/uri/ok.xsd", out _, out string? tryResolved));
        Assert.Equal("schemas/ok.xsd", tryResolved);

        // Valid via delegateSystem
        schemaFetchCount = 0;
        Assert.Equal(CatalogResolutionStatus.Resolved, resolver.ResolveSystemBytes("http://delegated.invalid/sys/ok.xsd", out bytes, out resolved));
        Assert.Equal(1, schemaFetchCount);
        Assert.Equal(okBytes, bytes.ToArray());
        Assert.Equal("schemas/ok.xsd", resolved);
        Assert.True(resolver.TryResolveSystemBytes("http://delegated.invalid/sys/ok.xsd", out _, out tryResolved));
        Assert.Equal("schemas/ok.xsd", tryResolved);

        // Valid via nextCatalog
        Assert.Equal(CatalogResolutionStatus.Resolved, resolver.ResolveUriBytes("urn:test:next:ok", out bytes, out resolved));
        Assert.Equal(okBytes, bytes.ToArray());
        Assert.Equal("schemas/ok.xsd", resolved);

        // Mapped-missing via delegateURI, delegateSystem, nextCatalog
        Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveUriBytes("http://delegated.invalid/uri/missing.xsd", out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);
        Assert.False(resolver.TryResolveUriBytes("http://delegated.invalid/uri/missing.xsd", out _, out _));

        Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveSystemBytes("http://delegated.invalid/sys/missing.xsd", out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);
        Assert.False(resolver.TryResolveSystemBytes("http://delegated.invalid/sys/missing.xsd", out _, out _));

        Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveUriBytes("urn:test:next:missing", out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);

        Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveUriBytes("http://next.invalid/missing.xsd", out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);

        Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveSystemBytes("urn:test:next:sys:missing", out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);

        // Unmapped (including prefix matching delegateURI whose child catalog has no entry)
        Assert.Equal(CatalogResolutionStatus.NotMapped, resolver.ResolveUriBytes("http://delegated.invalid/uri/unmapped.xsd", out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);

        Assert.Equal(CatalogResolutionStatus.NotMapped, resolver.ResolveUriBytes("http://other.invalid/unmapped.xsd", out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);

        Assert.Equal(CatalogResolutionStatus.NotMapped, resolver.ResolveSystemBytes("http://other.invalid/unmapped.xsd", out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolveUriBytes_And_ResolveSystemBytes_Classify_Unlinked_And_Respect_PrivacySafeDiagnostics_Filesystem(bool privacySafe)
    {
        string tempDir = CreateTempDir();
        try
        {
            string subDir = Path.Combine(tempDir, "sub");
            string schemasDir = Path.Combine(tempDir, "schemas");
            Directory.CreateDirectory(subDir);
            Directory.CreateDirectory(schemasDir);

            File.WriteAllText(Path.Combine(subDir, "delegate.xml"), """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <uri name="http://delegated.invalid/ok.xsd" uri="../schemas/ok.xsd"/>
                  <uri name="http://delegated.invalid/missing.xsd" uri="../schemas/missing.xsd"/>
                </catalog>
                """);
            File.WriteAllText(Path.Combine(subDir, "next.xml"), """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <system systemId="urn:test:missing-sys" uri="../schemas/missing-sys.xsd"/>
                </catalog>
                """);
            string okPath = Path.Combine(schemasDir, "ok.xsd");
            File.WriteAllText(okPath, "<ok/>");

            XmlCatalog root = XmlCatalog.Parse("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <delegateURI uriStartString="http://delegated.invalid/" catalog="sub/delegate.xml"/>
                  <nextCatalog catalog="sub/next.xml"/>
                </catalog>
                """);

            var resolver = new CatalogRestrictedResolver(
                root,
                tempDir,
                new XmlCatalogOptions { PrivacySafeDiagnostics = privacySafe });

            Assert.Equal(CatalogResolutionStatus.Resolved, resolver.ResolveUriBytes("http://delegated.invalid/ok.xsd", out ReadOnlyMemory<byte> bytes, out string? resolved));
            Assert.Equal("<ok/>", Encoding.UTF8.GetString(bytes.Span));
            if (privacySafe)
            {
                Assert.Equal("schemas/ok.xsd", resolved);
                Assert.DoesNotContain(tempDir, resolved, StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal(Path.GetFullPath(okPath), resolved);
            }

            Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveUriBytes("http://delegated.invalid/missing.xsd", out bytes, out resolved));
            Assert.True(bytes.IsEmpty);
            Assert.Null(resolved);

            Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveSystemBytes("urn:test:missing-sys", out bytes, out resolved));
            Assert.True(bytes.IsEmpty);
            Assert.Null(resolved);

            Assert.Equal(CatalogResolutionStatus.NotMapped, resolver.ResolveUriBytes("http://unmapped.invalid/missing.xsd", out bytes, out resolved));
            Assert.True(bytes.IsEmpty);
            Assert.Null(resolved);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    [Fact]
    public void ResolveExternalBytes_Classifies_Unlinked_Delegate_And_NextCatalog_Virtual()
    {
        const string rootCatalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
              <delegatePublic publicIdStartString="-//DEL-PUB//" catalog="sub/delegate-pub.xml"/>
              <delegateSystem systemIdStartString="http://delegated.invalid/sys/" catalog="sub/delegate-sys.xml"/>
              <group prefer="system">
                <public publicId="-//SYS-PREF//DTD X//EN" uri="dtd/ok.dtd"/>
              </group>
              <nextCatalog catalog="sub/next.xml"/>
            </catalog>
            """;
        const string delegatePubXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <public publicId="-//DEL-PUB//DTD Ok//EN" uri="../dtd/ok.dtd"/>
              <public publicId="-//DEL-PUB//DTD Missing//EN" uri="../dtd/missing-pub.dtd"/>
            </catalog>
            """;
        const string delegateSysXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <system systemId="http://delegated.invalid/sys/ok.dtd" uri="../dtd/ok.dtd"/>
              <system systemId="http://delegated.invalid/sys/missing.dtd" uri="../dtd/missing-sys.dtd"/>
            </catalog>
            """;
        const string nextCatalogXml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <public publicId="-//NEXT-PUB//DTD Ok//EN" uri="../dtd/ok.dtd"/>
              <public publicId="-//NEXT-PUB//DTD Missing//EN" uri="../dtd/missing-next-pub.dtd"/>
            </catalog>
            """;

        byte[] okBytes = Encoding.UTF8.GetBytes("<!ATTLIST r k CDATA \"ok\">");
        var virtualFiles = new Dictionary<string, ReadOnlyMemory<byte>>(StringComparer.Ordinal)
        {
            ["sub/delegate-pub.xml"] = Encoding.UTF8.GetBytes(delegatePubXml),
            ["sub/delegate-sys.xml"] = Encoding.UTF8.GetBytes(delegateSysXml),
            ["sub/next.xml"] = Encoding.UTF8.GetBytes(nextCatalogXml),
            ["dtd/ok.dtd"] = okBytes,
        };

        int dtdFetchCount = 0;
        XmlCatalog root = XmlCatalog.Parse(rootCatalogXml);
        var resolver = new CatalogRestrictedResolver(
            root,
            key =>
            {
                if (key.StartsWith("dtd/", StringComparison.Ordinal))
                    dtdFetchCount++;
                return virtualFiles.TryGetValue(key, out ReadOnlyMemory<byte> b) ? (ReadOnlyMemory<byte>?)b : null;
            });

        // Empty / null inputs -> NotMapped
        Assert.Equal(CatalogResolutionStatus.NotMapped, resolver.ResolveExternalBytes(null, null, out ReadOnlyMemory<byte> bytes, out string? resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);
        Assert.Equal(CatalogResolutionStatus.NotMapped, resolver.ResolveExternalBytes(string.Empty, string.Empty, out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);
        Assert.False(resolver.TryResolveExternalBytes(null, string.Empty, out _, out _));

        // Resolved via unlinked delegatePublic (single fetch)
        dtdFetchCount = 0;
        Assert.Equal(CatalogResolutionStatus.Resolved, resolver.ResolveExternalBytes("-//DEL-PUB//DTD Ok//EN", "http://unmapped.invalid/x.dtd", out bytes, out resolved));
        Assert.Equal(1, dtdFetchCount);
        Assert.Equal(okBytes, bytes.ToArray());
        Assert.Equal("dtd/ok.dtd", resolved);
        Assert.True(resolver.TryResolveExternalBytes("-//DEL-PUB//DTD Ok//EN", "http://unmapped.invalid/x.dtd", out _, out string? tryResolved));
        Assert.Equal("dtd/ok.dtd", tryResolved);

        // Resolved via unlinked delegateSystem and nextCatalog (publicId-only)
        dtdFetchCount = 0;
        Assert.Equal(CatalogResolutionStatus.Resolved, resolver.ResolveExternalBytes(null, "http://delegated.invalid/sys/ok.dtd", out bytes, out resolved));
        Assert.Equal(1, dtdFetchCount);
        Assert.Equal(okBytes, bytes.ToArray());
        Assert.Equal("dtd/ok.dtd", resolved);

        dtdFetchCount = 0;
        Assert.Equal(CatalogResolutionStatus.Resolved, resolver.ResolveExternalBytes("-//NEXT-PUB//DTD Ok//EN", null, out bytes, out resolved));
        Assert.Equal(1, dtdFetchCount);
        Assert.Equal(okBytes, bytes.ToArray());
        Assert.Equal("dtd/ok.dtd", resolved);

        // MappedNotFound via unlinked delegatePublic (publicId-only), delegateSystem, and nextCatalog (publicId-only)
        dtdFetchCount = 0;
        Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveExternalBytes("-//DEL-PUB//DTD Missing//EN", null, out bytes, out resolved));
        Assert.Equal(1, dtdFetchCount);
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);
        Assert.False(resolver.TryResolveExternalBytes("-//DEL-PUB//DTD Missing//EN", null, out _, out _));

        Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveExternalBytes("-//DEL-PUB//DTD Missing//EN", "http://unmapped.invalid/x.dtd", out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);

        Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveExternalBytes(null, "http://delegated.invalid/sys/missing.dtd", out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);

        Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveExternalBytes("-//NEXT-PUB//DTD Missing//EN", null, out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);
        Assert.False(resolver.TryResolveExternalBytes("-//NEXT-PUB//DTD Missing//EN", null, out _, out _));

        Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveExternalBytes("-//NEXT-PUB//DTD Missing//EN", "http://unmapped.invalid/y.dtd", out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);

        // NotMapped (including prefer="system" suppressing public entry when systemId is supplied, and unmatched child catalog)
        Assert.Equal(CatalogResolutionStatus.NotMapped, resolver.ResolveExternalBytes("-//SYS-PREF//DTD X//EN", "http://unmapped.invalid/x.dtd", out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);
        Assert.Equal(CatalogResolutionStatus.Resolved, resolver.ResolveExternalBytes("-//SYS-PREF//DTD X//EN", null, out bytes, out resolved));
        Assert.Equal("dtd/ok.dtd", resolved);

        Assert.Equal(CatalogResolutionStatus.NotMapped, resolver.ResolveExternalBytes("-//DEL-PUB//DTD Unmapped//EN", null, out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);

        Assert.Equal(CatalogResolutionStatus.NotMapped, resolver.ResolveExternalBytes("-//OTHER//DTD Unmapped//EN", "http://other.invalid/unmapped.dtd", out bytes, out resolved));
        Assert.True(bytes.IsEmpty);
        Assert.Null(resolved);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ResolveExternalBytes_Classifies_Unlinked_And_Respects_PrivacySafeDiagnostics_Filesystem(bool privacySafe)
    {
        string tempDir = CreateTempDir();
        try
        {
            string subDir = Path.Combine(tempDir, "sub");
            string dtdDir = Path.Combine(tempDir, "dtd");
            Directory.CreateDirectory(subDir);
            Directory.CreateDirectory(dtdDir);

            File.WriteAllText(Path.Combine(subDir, "delegate-pub.xml"), """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <public publicId="-//DEL-PUB//DTD Ok//EN" uri="../dtd/ok.dtd"/>
                  <public publicId="-//DEL-PUB//DTD Missing//EN" uri="../dtd/missing-pub.dtd"/>
                </catalog>
                """);
            File.WriteAllText(Path.Combine(subDir, "next.xml"), """
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                  <public publicId="-//NEXT-PUB//DTD Missing//EN" uri="../dtd/missing-next.dtd"/>
                </catalog>
                """);
            string okPath = Path.Combine(dtdDir, "ok.dtd");
            File.WriteAllText(okPath, "<!ATTLIST r k CDATA \"ok\">");

            XmlCatalog root = XmlCatalog.Parse("""
                <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog" prefer="public">
                  <delegatePublic publicIdStartString="-//DEL-PUB//" catalog="sub/delegate-pub.xml"/>
                  <nextCatalog catalog="sub/next.xml"/>
                </catalog>
                """);

            var resolver = new CatalogRestrictedResolver(
                root,
                tempDir,
                new XmlCatalogOptions { PrivacySafeDiagnostics = privacySafe });

            Assert.Equal(CatalogResolutionStatus.Resolved, resolver.ResolveExternalBytes("-//DEL-PUB//DTD Ok//EN", "http://unmapped.invalid/ok.dtd", out ReadOnlyMemory<byte> bytes, out string? resolved));
            Assert.Equal("<!ATTLIST r k CDATA \"ok\">", Encoding.UTF8.GetString(bytes.Span));
            if (privacySafe)
            {
                Assert.Equal("dtd/ok.dtd", resolved);
                Assert.DoesNotContain(tempDir, resolved, StringComparison.Ordinal);
            }
            else
            {
                Assert.Equal(Path.GetFullPath(okPath), resolved);
            }

            Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveExternalBytes("-//DEL-PUB//DTD Missing//EN", null, out bytes, out resolved));
            Assert.True(bytes.IsEmpty);
            Assert.Null(resolved);

            Assert.Equal(CatalogResolutionStatus.MappedNotFound, resolver.ResolveExternalBytes("-//NEXT-PUB//DTD Missing//EN", null, out bytes, out resolved));
            Assert.True(bytes.IsEmpty);
            Assert.Null(resolved);

            Assert.Equal(CatalogResolutionStatus.NotMapped, resolver.ResolveExternalBytes("-//OTHER//DTD Missing//EN", "http://unmapped.invalid/missing.dtd", out bytes, out resolved));
            Assert.True(bytes.IsEmpty);
            Assert.Null(resolved);
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"stx-cat-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
