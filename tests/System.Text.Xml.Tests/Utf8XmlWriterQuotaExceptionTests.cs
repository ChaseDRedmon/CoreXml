using System.Buffers;
using System.Text.Xml;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class Utf8XmlWriterQuotaExceptionTests
{
    [Fact]
    public void Utf8XmlWriter_ThrowsTypedXmlProcessingException_ForAllFiveQuotaKinds()
    {
        // MaxDepthExceeded
        {
            var buf = new ArrayBufferWriter<byte>();
            using var w = new Utf8XmlWriter(buf, new XmlWriterOptions { MaxDepth = 1 });
            w.StartElement("r");
            XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => w.StartElement("c"));
            Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded, ex.FailureKind);
        }

        // MaxAttributesExceeded
        {
            var buf = new ArrayBufferWriter<byte>();
            using var w = new Utf8XmlWriter(buf, new XmlWriterOptions { MaxAttributes = 1 });
            w.StartElement("r");
            w.Attribute("a", "1");
            XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => w.Attribute("b", "2"));
            Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded, ex.FailureKind);
        }

        // MaxNamespaceDeclarationsExceeded
        {
            var buf = new ArrayBufferWriter<byte>();
            using var w = new Utf8XmlWriter(buf, new XmlWriterOptions { NamespaceMode = true, MaxAttributes = 8, MaxNamespaceDeclarations = 1 });
            w.StartElement("r");
            w.Attribute("xmlns:a", "urn:a");
            XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => w.Attribute("xmlns:b", "urn:b"));
            Assert.Equal(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded, ex.FailureKind);
        }

        // MaxNameLengthExceeded
        {
            var buf = new ArrayBufferWriter<byte>();
            using var w = new Utf8XmlWriter(buf, new XmlWriterOptions { MaxNameLength = 3 });
            XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => w.StartElement("abcd"));
            Assert.Equal(XmlProcessingFailureKind.MaxNameLengthExceeded, ex.FailureKind);

            using var wUtf8 = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxNameLength = 3 });
            XmlProcessingException exUtf8 = Assert.Throws<XmlProcessingException>(() => wUtf8.StartElementUtf8("abcd"u8));
            Assert.Equal(XmlProcessingFailureKind.MaxNameLengthExceeded, exUtf8.FailureKind);
        }

        // MaxSizeExceeded (document byte quota)
        {
            var buf = new ArrayBufferWriter<byte>();
            using var w = new Utf8XmlWriter(buf, new XmlWriterOptions { MaxDocumentBytes = 8 });
            w.StartElement("r");
            XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => w.Text("0123456789"));
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, ex.FailureKind);
        }
    }

    [Fact]
    public void RawXmlFragmentValidator_ThrowsTypedXmlProcessingException_WithoutDowngradingToInvalidOperation()
    {
        // MaxDepthExceeded
        {
            using var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 1, NamespaceMode = true, LexicalMode = true });
            w.StartElement("r");
            XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => w.WriteRawUtf8("<c/>"u8));
            Assert.Equal(XmlProcessingFailureKind.MaxDepthExceeded, ex.FailureKind);
        }

        // MaxAttributesExceeded
        {
            using var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 4, MaxAttributes = 1, NamespaceMode = true, LexicalMode = true });
            w.StartElement("r");
            XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => w.WriteRawUtf8("<c a=\"1\" b=\"2\"/>"u8));
            Assert.Equal(XmlProcessingFailureKind.MaxAttributesExceeded, ex.FailureKind);
        }

        // MaxNamespaceDeclarationsExceeded
        {
            using var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 4, MaxAttributes = 8, MaxNamespaceDeclarations = 1, NamespaceMode = true, LexicalMode = true });
            w.StartElement("r");
            XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => w.WriteRawUtf8("<c xmlns:a=\"urn:a\" xmlns:b=\"urn:b\"/>"u8));
            Assert.Equal(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded, ex.FailureKind);
        }

        // MaxNameLengthExceeded
        {
            using var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 4, MaxNameLength = 3, NamespaceMode = true, LexicalMode = true });
            w.StartElement("r");
            XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => w.WriteRawUtf8("<abcd/>"u8));
            Assert.Equal(XmlProcessingFailureKind.MaxNameLengthExceeded, ex.FailureKind);
        }

        // MaxSizeExceeded
        {
            using var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 4, MaxDocumentBytes = 10, NamespaceMode = true, LexicalMode = true });
            w.StartElement("r");
            XmlProcessingException ex = Assert.Throws<XmlProcessingException>(() => w.WriteRawUtf8("<c>0123456789</c>"u8));
            Assert.Equal(XmlProcessingFailureKind.MaxSizeExceeded, ex.FailureKind);
        }
    }

    [Fact]
    public void Utf8XmlWriter_PreservesInvalidOperationAndArgumentException_ForNonQuotaMisuse()
    {
        var buf = new ArrayBufferWriter<byte>();
        using var w = new Utf8XmlWriter(buf, new XmlWriterOptions { MaxDepth = 4 });
        Assert.Throws<ArgumentException>(() => w.StartElement(""));

        using var w2 = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 4 });
        Assert.Throws<InvalidOperationException>(() => w2.Attribute("a", "1"));

        using var w3 = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 4 });
        w3.StartElement("r");
        w3.EndElement();
        Assert.Throws<InvalidOperationException>(() => w3.StartElement("secondRoot"));
    }
}
