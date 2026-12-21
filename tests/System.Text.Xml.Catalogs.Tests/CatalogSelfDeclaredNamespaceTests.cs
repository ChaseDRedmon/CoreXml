using System.Text.Xml.Catalogs;
using Xunit;

namespace SystemTextXml.Catalogs.Tests;

public sealed class CatalogSelfDeclaredNamespaceTests
{
    [Fact]
    public void Parse_RecognizesSelfDeclaredDefaultAndPrefixedChildNamespaces_AndIgnoresUndeclaredChildren()
    {
        const string xml = """
            <c:catalog xmlns:c="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <system xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog"
                      systemId="http://example.invalid/default-self.xsd"
                      uri="file:///schemas/default-self.xsd"/>
              <p:system xmlns:p="urn:oasis:names:tc:entity:xmlns:xml:catalog"
                        systemId="http://example.invalid/prefixed-self.xsd"
                        uri="file:///schemas/prefixed-self.xsd"/>
              <g:group xmlns:g="urn:oasis:names:tc:entity:xmlns:xml:catalog">
                <g:public publicId="-//Example//SELF//EN" uri="file:///schemas/self.dtd"/>
              </g:group>
              <system xmlns=""
                      systemId="http://example.invalid/undeclared.xsd"
                      uri="file:///schemas/undeclared.xsd"/>
            </c:catalog>
            """;

        XmlCatalog catalog = XmlCatalog.Parse(xml, baseUri: "file:///catalogs/self-ns.xml");

        Assert.True(catalog.TryResolveSystem("http://example.invalid/default-self.xsd", out string? defaultSelf));
        Assert.Equal("file:///schemas/default-self.xsd", defaultSelf);
        Assert.True(catalog.TryResolveSystem("http://example.invalid/prefixed-self.xsd", out string? prefixedSelf));
        Assert.Equal("file:///schemas/prefixed-self.xsd", prefixedSelf);
        Assert.True(catalog.TryResolvePublic("-//Example//SELF//EN", out string? pubSelf));
        Assert.Equal("file:///schemas/self.dtd", pubSelf);
        Assert.False(catalog.TryResolveSystem("http://example.invalid/undeclared.xsd", out _));
    }

    [Fact]
    public void Parse_ChildWithXmlnsEmptyInsideDefaultNamespaceCatalog_IsIgnored()
    {
        const string xml = """
            <catalog xmlns="urn:oasis:names:tc:entity:xmlns:xml:catalog">
              <system xmlns=""
                      systemId="http://example.invalid/should-ignore.xsd"
                      uri="file:///schemas/ignored.xsd"/>
              <system systemId="http://example.invalid/should-keep.xsd"
                      uri="file:///schemas/kept.xsd"/>
            </catalog>
            """;

        XmlCatalog catalog = XmlCatalog.Parse(xml, baseUri: "file:///catalogs/empty-ns.xml");

        Assert.False(catalog.TryResolveSystem("http://example.invalid/should-ignore.xsd", out _));
        Assert.True(catalog.TryResolveSystem("http://example.invalid/should-keep.xsd", out string? kept));
        Assert.Equal("file:///schemas/kept.xsd", kept);
    }

    [Theory]
    [InlineData("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\" ghost:attr=\"1\"/>")]
    [InlineData("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><system ghost:attr=\"1\" systemId=\"http://example.invalid/a.xsd\" uri=\"file:///schemas/a.xsd\"/></catalog>")]
    [InlineData("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><ghost:system systemId=\"http://example.invalid/a.xsd\" uri=\"file:///schemas/a.xsd\"/></catalog>")]
    public void Parse_UnboundElementOrAttributePrefix_ThrowsSyntaxError(string xml)
    {
        XmlCatalogException ex = Assert.Throws<XmlCatalogException>(() =>
            XmlCatalog.Parse(xml, baseUri: "file:///catalogs/unbound.xml"));
        Assert.Equal(XmlCatalogFailureKind.SyntaxError, ex.FailureKind);
        Assert.Contains("Undeclared XML namespace prefix", ex.Message, StringComparison.Ordinal);
    }
}
