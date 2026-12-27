using CoreXml.Catalogs;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Catalogs.Tests;

public sealed class High1StrictUtf8Tests
{
    [Test]
    public void XmlCatalog_ParseStringWithUnpairedSurrogate_ThrowsSyntaxErrorMatchingByteSpan()
    {
        byte[] badBytes = [.. "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><system systemId=\"a\" uri=\""u8, 0xFF, .. "\"/></catalog>"u8];
        XmlCatalogException bytesEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => XmlCatalog.Parse(badBytes));
        bytesEx.FailureKind.ShouldBe(XmlCatalogFailureKind.SyntaxError);

        string badString = "<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"><system systemId=\"a\" uri=\"bad\uD800\"/></catalog>";
        XmlCatalogException strEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => XmlCatalog.Parse(badString));
        strEx.FailureKind.ShouldBe(XmlCatalogFailureKind.SyntaxError);
    }
}
