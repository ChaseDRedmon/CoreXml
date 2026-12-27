using System.Buffers;
using CoreXml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class Utf8XmlWriterQuotaExceptionTests
{
    [Test]
    public void Utf8XmlWriter_ThrowsTypedXmlProcessingException_ForAllFiveQuotaKinds()
    {
        // MaxDepthExceeded
        {
            var buf = new ArrayBufferWriter<byte>();
            using var w = new Utf8XmlWriter(buf, new XmlWriterOptions { MaxDepth = 1 });
            w.StartElement("r");
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.StartElement("c"));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // MaxAttributesExceeded
        {
            var buf = new ArrayBufferWriter<byte>();
            using var w = new Utf8XmlWriter(buf, new XmlWriterOptions { MaxAttributes = 1 });
            w.StartElement("r");
            w.Attribute("a", "1");
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.Attribute("b", "2"));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
        }

        // MaxNamespaceDeclarationsExceeded
        {
            var buf = new ArrayBufferWriter<byte>();
            using var w = new Utf8XmlWriter(buf, new XmlWriterOptions { NamespaceMode = true, MaxAttributes = 8, MaxNamespaceDeclarations = 1 });
            w.StartElement("r");
            w.Attribute("xmlns:a", "urn:a");
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.Attribute("xmlns:b", "urn:b"));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
        }

        // MaxNameLengthExceeded
        {
            var buf = new ArrayBufferWriter<byte>();
            using var w = new Utf8XmlWriter(buf, new XmlWriterOptions { MaxNameLength = 3 });
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.StartElement("abcd"));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);

            using var wUtf8 = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxNameLength = 3 });
            XmlProcessingException exUtf8 = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => wUtf8.StartElementUtf8("abcd"u8));
            exUtf8.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        }

        // MaxSizeExceeded (document byte quota)
        {
            var buf = new ArrayBufferWriter<byte>();
            using var w = new Utf8XmlWriter(buf, new XmlWriterOptions { MaxDocumentBytes = 8 });
            w.StartElement("r");
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.Text("0123456789"));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }
    }

    [Test]
    public void RawXmlFragmentValidator_ThrowsTypedXmlProcessingException_WithoutDowngradingToInvalidOperation()
    {
        // MaxDepthExceeded
        {
            using var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 1, NamespaceMode = true, LexicalMode = true });
            w.StartElement("r");
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.WriteRawUtf8("<c/>"u8));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxDepthExceeded);
        }

        // MaxAttributesExceeded
        {
            using var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 4, MaxAttributes = 1, NamespaceMode = true, LexicalMode = true });
            w.StartElement("r");
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.WriteRawUtf8("<c a=\"1\" b=\"2\"/>"u8));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxAttributesExceeded);
        }

        // MaxNamespaceDeclarationsExceeded
        {
            using var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 4, MaxAttributes = 8, MaxNamespaceDeclarations = 1, NamespaceMode = true, LexicalMode = true });
            w.StartElement("r");
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.WriteRawUtf8("<c xmlns:a=\"urn:a\" xmlns:b=\"urn:b\"/>"u8));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNamespaceDeclarationsExceeded);
        }

        // MaxNameLengthExceeded
        {
            using var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 4, MaxNameLength = 3, NamespaceMode = true, LexicalMode = true });
            w.StartElement("r");
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.WriteRawUtf8("<abcd/>"u8));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxNameLengthExceeded);
        }

        // MaxSizeExceeded
        {
            using var w = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 4, MaxDocumentBytes = 10, NamespaceMode = true, LexicalMode = true });
            w.StartElement("r");
            XmlProcessingException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlProcessingException>(() => w.WriteRawUtf8("<c>0123456789</c>"u8));
            ex.FailureKind.ShouldBe(XmlProcessingFailureKind.MaxSizeExceeded);
        }
    }

    [Test]
    public void Utf8XmlWriter_PreservesInvalidOperationAndArgumentException_ForNonQuotaMisuse()
    {
        var buf = new ArrayBufferWriter<byte>();
        using var w = new Utf8XmlWriter(buf, new XmlWriterOptions { MaxDepth = 4 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentException>(() => w.StartElement(""));

        using var w2 = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 4 });
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w2.Attribute("a", "1"));

        using var w3 = new Utf8XmlWriter(new ArrayBufferWriter<byte>(), new XmlWriterOptions { MaxDepth = 4 });
        w3.StartElement("r");
        w3.EndElement();
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() => w3.StartElement("secondRoot"));
    }
}
