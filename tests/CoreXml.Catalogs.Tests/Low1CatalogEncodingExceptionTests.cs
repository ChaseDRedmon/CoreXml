using System.Text;
using CoreXml.Catalogs;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Catalogs.Tests;

public sealed class Low1CatalogEncodingExceptionTests
{
    public static IEnumerable<TestCaseData> UnsupportedCatalogEncodingPayloads()
    {
        yield return new TestCaseData("iso-8859-1-decl", Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"ISO-8859-1\"?><catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"));
        yield return new TestCaseData("windows-1252-decl", Encoding.ASCII.GetBytes("<?xml version=\"1.0\" encoding=\"windows-1252\"?><catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>"));
        yield return new TestCaseData("utf-16le-bom", (byte[])[0xFF, 0xFE, .. Encoding.Unicode.GetBytes("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>")]);
        yield return new TestCaseData("utf-16be-bom", (byte[])[0xFE, 0xFF, .. Encoding.BigEndianUnicode.GetBytes("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>")]);
        yield return new TestCaseData("utf-32le-bom", (byte[])[0xFF, 0xFE, 0x00, 0x00, .. new UTF32Encoding(false, false).GetBytes("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>")]);
        yield return new TestCaseData("utf-32be-bom", (byte[])[0x00, 0x00, 0xFE, 0xFF, .. new UTF32Encoding(true, false).GetBytes("<catalog xmlns=\"urn:oasis:names:tc:entity:xmlns:xml:catalog\"/>")]);
    }
    [TestCaseSource(nameof(UnsupportedCatalogEncodingPayloads))]
    public void Issue1320_XmlCatalog_ParseBytesAndStream_WrapsNotSupportedEncodingIntoXmlCatalogException(string caseName, byte[] payload)
    {
        _ = caseName;

        // Default options (PrivacySafeDiagnostics = true): wraps into XmlCatalogException without leaking inner exception.
        XmlCatalogException spanEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => XmlCatalog.Parse(payload));
        spanEx.FailureKind.ShouldBe(XmlCatalogFailureKind.SyntaxError);
        spanEx.InnerException.ShouldBeNull();

        using (var ms = new MemoryStream(payload))
        {
            XmlCatalogException streamEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => XmlCatalog.Parse(ms));
            streamEx.FailureKind.ShouldBe(XmlCatalogFailureKind.SyntaxError);
            streamEx.InnerException.ShouldBeNull();
        }

        // PrivacySafeDiagnostics = false: preserves NotSupportedException as InnerException.
        var detailed = new XmlCatalogOptions { PrivacySafeDiagnostics = false };
        XmlCatalogException detailedSpanEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => XmlCatalog.Parse(payload, detailed));
        detailedSpanEx.FailureKind.ShouldBe(XmlCatalogFailureKind.SyntaxError);
        detailedSpanEx.InnerException.ShouldBeOfType<NotSupportedException>();

        using (var ms = new MemoryStream(payload))
        {
            XmlCatalogException detailedStreamEx = ShouldlyTestExtensions.ShouldThrowExact<XmlCatalogException>(() => XmlCatalog.Parse(ms, detailed));
            detailedStreamEx.FailureKind.ShouldBe(XmlCatalogFailureKind.SyntaxError);
            detailedStreamEx.InnerException.ShouldBeOfType<NotSupportedException>();
        }
    }
}
