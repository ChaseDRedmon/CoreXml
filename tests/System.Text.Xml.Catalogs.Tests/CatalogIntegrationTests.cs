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

    private static string CreateTempDir()
    {
        string path = Path.Combine(Path.GetTempPath(), $"stx-cat-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }
}
