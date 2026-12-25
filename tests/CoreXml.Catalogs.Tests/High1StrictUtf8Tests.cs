using CoreXml.Catalogs;
using Xunit;

namespace CoreXml.Catalogs.Tests;

public sealed class High1StrictUtf8Tests
{
    [Fact]
    public void XmlCatalog_ParseStringWithUnpairedSurrogate_ThrowsSyntaxErrorMatchingByteSpan()
    {
        byte[] badBytes = [.. "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><system systemId=\"a\" uri=\""u8, 0xFF, .. "\"/></catalog>"u8];
        XmlCatalogException bytesEx = Assert.Throws<XmlCatalogException>(() => XmlCatalog.Parse(badBytes));
        Assert.Equal(XmlCatalogFailureKind.SyntaxError, bytesEx.FailureKind);

        string badString = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><system systemId=\"a\" uri=\"bad\uD800\"/></catalog>";
        XmlCatalogException strEx = Assert.Throws<XmlCatalogException>(() => XmlCatalog.Parse(badString));
        Assert.Equal(XmlCatalogFailureKind.SyntaxError, strEx.FailureKind);
    }
}
