using CoreXml.Catalogs;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Catalogs.Tests;

public sealed class CatalogSelfDeclaredNamespaceTests
{
    [Test]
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

        catalog.TryResolveSystem("http://example.invalid/default-self.xsd", out string? defaultSelf).ShouldBeTrue();
        defaultSelf.ShouldBe("file:///schemas/default-self.xsd");
        catalog.TryResolveSystem("http://example.invalid/prefixed-self.xsd", out string? prefixedSelf).ShouldBeTrue();
        prefixedSelf.ShouldBe("file:///schemas/prefixed-self.xsd");
        catalog.TryResolvePublic("-//Example//SELF//EN", out string? pubSelf).ShouldBeTrue();
        pubSelf.ShouldBe("file:///schemas/self.dtd");
        catalog.TryResolveSystem("http://example.invalid/undeclared.xsd", out _).ShouldBeFalse();
    }

    [Test]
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

        catalog.TryResolveSystem("http://example.invalid/should-ignore.xsd", out _).ShouldBeFalse();
        catalog.TryResolveSystem("http://example.invalid/should-keep.xsd", out string? kept).ShouldBeTrue();
        kept.ShouldBe("file:///schemas/kept.xsd");
    }
    [TestCase("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\" ghost:attr=\"1\"/>")]
    [TestCase("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><system ghost:attr=\"1\" systemId=\"http://example.invalid/a.xsd\" uri=\"file:///schemas/a.xsd\"/></catalog>")]
    [TestCase("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><ghost:system systemId=\"http://example.invalid/a.xsd\" uri=\"file:///schemas/a.xsd\"/></catalog>")]
    public void Parse_UnboundElementOrAttributePrefix_ThrowsSyntaxError(string xml)
    {
        XmlCatalogException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() =>
            XmlCatalog.Parse(xml, baseUri: "file:///catalogs/unbound.xml"));
        ex.FailureKind.ShouldBe(XmlCatalogFailureKind.SyntaxError);
        ex.Message.ShouldContain("Undeclared XML namespace prefix",Shouldly.Case.Sensitive);
    }
}
