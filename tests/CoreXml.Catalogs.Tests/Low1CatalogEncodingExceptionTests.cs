using System.Text;
using CoreXml.Catalogs;
using Xunit;

namespace CoreXml.Catalogs.Tests;

public sealed class Low1CatalogEncodingExceptionTests
{
    public static TheoryData<string, byte[]> UnsupportedCatalogEncodingPayloads() => new()
    {
        { "iso-8859-1-decl", Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>") },
        { "windows-1252-decl", Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"windows-1252\"?><catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>") },
        { "utf-16le-bom", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>")] },
        { "utf-16be-bom", [0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>")] },
        { "utf-32le-bom", [0xFF, 0xFE, 0x00, 0x00, .. new UTF32Encoding(false, false).GetBytes("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>")] },
        { "utf-32be-bom", [0x00, 0x00, 0xFE, 0xFF, .. new UTF32Encoding(true, false).GetBytes("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>")] },
    };

    [Theory]
    [MemberData(nameof(UnsupportedCatalogEncodingPayloads))]
    public void Issue1320_XmlCatalog_ParseBytesAndStream_WrapsNotSupportedEncodingIntoXmlCatalogException(string caseName, byte[] payload)
    {
        _ = caseName;

        // Default options (PrivacySafeDiagnostics = true): wraps into XmlCatalogException without leaking inner exception.
        XmlCatalogException spanEx = Assert.Throws<XmlCatalogException>(() => XmlCatalog.Parse(payload));
        Assert.Equal(XmlCatalogFailureKind.SyntaxError, spanEx.FailureKind);
        Assert.Null(spanEx.InnerException);

        using (var ms = new MemoryStream(payload))
        {
            XmlCatalogException streamEx = Assert.Throws<XmlCatalogException>(() => XmlCatalog.Parse(ms));
            Assert.Equal(XmlCatalogFailureKind.SyntaxError, streamEx.FailureKind);
            Assert.Null(streamEx.InnerException);
        }

        // PrivacySafeDiagnostics = false: preserves NotSupportedException as InnerException.
        var detailed = new XmlCatalogOptions { PrivacySafeDiagnostics = false };
        XmlCatalogException detailedSpanEx = Assert.Throws<XmlCatalogException>(() => XmlCatalog.Parse(payload, detailed));
        Assert.Equal(XmlCatalogFailureKind.SyntaxError, detailedSpanEx.FailureKind);
        Assert.IsType<NotSupportedException>(detailedSpanEx.InnerException);

        using (var ms = new MemoryStream(payload))
        {
            XmlCatalogException detailedStreamEx = Assert.Throws<XmlCatalogException>(() => XmlCatalog.Parse(ms, detailed));
            Assert.Equal(XmlCatalogFailureKind.SyntaxError, detailedStreamEx.FailureKind);
            Assert.IsType<NotSupportedException>(detailedStreamEx.InnerException);
        }
    }
}
