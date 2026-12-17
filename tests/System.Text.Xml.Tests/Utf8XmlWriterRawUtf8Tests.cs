using System.Buffers;
using System.Globalization;
using System.Text;
using Xunit;

namespace System.Text.Xml.Tests;

public sealed class Utf8XmlWriterRawUtf8Tests
{
    [Fact]
    public void WriteRawUtf8_ValidElementsAttributesTextAndEmptyElements_Succeeds()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 16, maxNameLength: 128, maxAttributes: 16, maxDocumentBytes: 8192);
        writer.StartElement("root");
        writer.Attribute("id", "1");
        writer.WriteRawUtf8("hello <a x=\"1\" y=\"&amp;\">world</a><b/> tail"u8);
        writer.EndElement();
        writer.Complete();

        Assert.Equal("<root id=\"1\">hello <a x=\"1\" y=\"&amp;\">world</a><b/> tail</root>", Encoding.UTF8.GetString(sink.WrittenSpan));
    }

    [Fact]
    public void WriteRawUtf8_EmptySpan_SealsPendingStartTagWithoutWritingBytes()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 4096, namespaceMode: true);
        writer.StartElement("root");
        writer.Attribute("xmlns", "urn:test");
        writer.WriteRawUtf8(ReadOnlySpan<byte>.Empty);
        writer.EndElement();
        writer.Complete();

        Assert.Equal("<root xmlns=\"urn:test\"></root>", Encoding.UTF8.GetString(sink.WrittenSpan));
    }

    [Fact]
    public void WriteRawUtf8_NamespaceMode_InheritsOpenPendingStartTagAndInnerDeclarations()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 16, maxNameLength: 128, maxAttributes: 16, maxDocumentBytes: 8192, namespaceMode: true);
        writer.StartElement("p:root");
        writer.Attribute("xmlns:p", "urn:parent");
        // Prefix 'p' comes from the still-open pending start tag; 'q' is declared after attribute usage in the fragment.
        writer.WriteRawUtf8("<p:child p:a=\"1\" q:b=\"2\" xmlns:q=\"urn:child&amp;1\"><inner xmlns=\"\"/></p:child>"u8);
        writer.EndElement();
        writer.Complete();

        Assert.Equal(
            "<p:root xmlns:p=\"urn:parent\"><p:child p:a=\"1\" q:b=\"2\" xmlns:q=\"urn:child&amp;1\"><inner xmlns=\"\"/></p:child></p:root>",
            Encoding.UTF8.GetString(sink.WrittenSpan));
    }

    [Fact]
    public void WriteRawUtf8_LexicalMode_AllowsCommentsCDataAndProcessingInstructions()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(
            sink,
            maxDepth: 16,
            maxNameLength: 128,
            maxAttributes: 16,
            maxDocumentBytes: 8192,
            namespaceMode: true,
            lexicalMode: true);
        writer.StartElement("root");
        writer.WriteRawUtf8("<!-- note --><?pi data?><![CDATA[a < b & c]]><item/>"u8);
        writer.EndElement();
        writer.Complete();

        Assert.Equal(
            "<root><!-- note --><?pi data?><![CDATA[a < b & c]]><item/></root>",
            Encoding.UTF8.GetString(sink.WrittenSpan));
    }

    [Theory]
    [InlineData("<!-- comment -->")]
    [InlineData("<![CDATA[abc]]>")]
    [InlineData("<?target data?>")]
    public void WriteRawUtf8_WithoutLexicalMode_RejectsLexicalConstructsAndFaultsWriter(string fragment)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 16, maxNameLength: 128, maxAttributes: 16, maxDocumentBytes: 8192, namespaceMode: true, lexicalMode: false);
        writer.StartElement("root");
        int before = sink.WrittenCount;

        Assert.Throws<InvalidOperationException>(() => writer.WriteRawUtf8(Encoding.UTF8.GetBytes(fragment)));
        Assert.Equal(before, sink.WrittenCount);
        Assert.Throws<InvalidOperationException>(() => writer.Text("after"));

        writer.Reset();
        writer.StartElement("ok");
        writer.EndElement();
        writer.Complete();
    }

    [Fact]
    public void WriteRawUtf8_OutsideElement_ThrowsInvalidOperationException()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 4096);
        Assert.Throws<InvalidOperationException>(() => writer.WriteRawUtf8("<a/>"u8));
        Assert.Equal(0, sink.WrittenCount);
    }

    [Theory]
    [InlineData("<a></b>")]
    [InlineData("<a>")]
    [InlineData("</a>")]
    [InlineData("</r><evil/>")]
    [InlineData("</r><r>")]
    [InlineData("<!DOCTYPE foo><a/>")]
    [InlineData("<?xml version=\"1.0\"?><a/>")]
    [InlineData("bad ]]> text")]
    [InlineData("&unknown;")]
    [InlineData("&#0;")]
    [InlineData("&#xD800;")]
    [InlineData("<a x=\"1\" x=\"2\"/>")]
    public void WriteRawUtf8_MalformedOrDisallowedFragment_ThrowsXmlProcessingExceptionWithoutAdvancing(string fragment)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 16, maxNameLength: 128, maxAttributes: 16, maxDocumentBytes: 8192, namespaceMode: true, lexicalMode: true);
        writer.StartElement("root");
        int before = sink.WrittenCount;

        Assert.Throws<XmlProcessingException>(() => writer.WriteRawUtf8(Encoding.UTF8.GetBytes(fragment)));
        Assert.Equal(before, sink.WrittenCount);
    }

    [Fact]
    public void WriteRawUtf8_InvalidUtf8AndNullByte_ThrowsXmlProcessingException()
    {
        var sink1 = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(sink1, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 4096))
        {
            writer.StartElement("root");
            Assert.Throws<XmlProcessingException>(() => writer.WriteRawUtf8([0xC0, 0xAF]));
        }

        var sink2 = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8XmlWriter(sink2, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 4096))
        {
            writer.StartElement("root");
            Assert.Throws<XmlProcessingException>(() => writer.WriteRawUtf8([(byte)'a', 0x00, (byte)'b']));
        }
    }

    [Fact]
    public void WriteRawUtf8_BracketSuffixSplit_RejectsCDataEndAcrossBoundary()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 4096, namespaceMode: true);
        writer.StartElement("root");
        writer.Text("abc]]");
        int before = sink.WrittenCount;

        Assert.Throws<XmlProcessingException>(() => writer.WriteRawUtf8(">def"u8));
        Assert.Equal(before, sink.WrittenCount);
    }

    [Theory]
    [InlineData("<u:child/>")]
    [InlineData("<child u:a=\"1\"/>")]
    [InlineData("<xmlns:child/>")]
    [InlineData("<child xmlns:p=\"\"/>")]
    [InlineData("<child xmlns:a=\"urn:1\" xmlns:b=\"urn:1\" a:x=\"1\" b:x=\"2\"/>")]
    [InlineData("<a:b:c xmlns:a=\"urn:1\"/>")]
    [InlineData("<a:1 xmlns:a=\"urn:1\"/>")]
    [InlineData("<?ns:pi data?>")]
    public void WriteRawUtf8_NamespaceViolations_ThrowsXmlProcessingException(string fragment)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 16, maxNameLength: 128, maxAttributes: 16, maxDocumentBytes: 8192, namespaceMode: true, lexicalMode: true);
        writer.StartElement("root");
        int before = sink.WrittenCount;

        Assert.Throws<XmlProcessingException>(() => writer.WriteRawUtf8(Encoding.UTF8.GetBytes(fragment)));
        Assert.Equal(before, sink.WrittenCount);
    }

    [Theory]
    [InlineData("<p:child/>")]
    [InlineData("<child p:a=\"1\"/>")]
    public void WriteRawUtf8_NonNamespaceMode_RejectsColonsInNames(string fragment)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 16, maxNameLength: 128, maxAttributes: 16, maxDocumentBytes: 8192, namespaceMode: false);
        writer.StartElement("root");
        Assert.Throws<XmlProcessingException>(() => writer.WriteRawUtf8(Encoding.UTF8.GetBytes(fragment)));
    }

    [Fact]
    public void WriteRawUtf8_FourthEdition_RejectsFifthEditionOnlyNameChars()
    {
        // U+037F (Greek Capital Letter Yot) is legal in XML 1.0 Fifth Edition but disallowed in Fourth Edition.
        byte[] fifthOnlyElement = Encoding.UTF8.GetBytes("<\u037F/>");

        var fifthSink = new ArrayBufferWriter<byte>();
        using (var fifth = new Utf8XmlWriter(fifthSink, Xml10Edition.Fifth, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 4096))
        {
            fifth.StartElement("root");
            fifth.WriteRawUtf8(fifthOnlyElement);
            fifth.EndElement();
            fifth.Complete();
        }
        Assert.Contains("\u037F", Encoding.UTF8.GetString(fifthSink.WrittenSpan), StringComparison.Ordinal);

        var fourthSink = new ArrayBufferWriter<byte>();
        using var fourth = new Utf8XmlWriter(fourthSink, Xml10Edition.Fourth, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 4096);
        fourth.StartElement("root");
        Assert.Throws<XmlProcessingException>(() => fourth.WriteRawUtf8(fifthOnlyElement));
    }

    [Fact]
    public void WriteRawUtf8_EnforcesDepthAttributeNameLengthAndDocumentByteQuotas()
    {
        // Depth quota: maxDepth=2 allows <root><a/></root> (depth 2), rejects <root><a><b/></a></root> (depth 3).
        var depthOk = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(depthOk, maxDepth: 2, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 4096))
        {
            w.StartElement("root");
            w.WriteRawUtf8("<a/>"u8);
            w.EndElement();
            w.Complete();
        }
        Assert.Equal("<root><a/></root>", Encoding.UTF8.GetString(depthOk.WrittenSpan));

        var depthFail = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(depthFail, maxDepth: 2, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 4096))
        {
            w.StartElement("root");
            Assert.Throws<InvalidOperationException>(() => w.WriteRawUtf8("<a><b/></a>"u8));
        }

        // Attribute quota: maxAttributes=1 rejects 2 attributes.
        var attrFail = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(attrFail, maxDepth: 8, maxNameLength: 64, maxAttributes: 1, maxDocumentBytes: 4096))
        {
            w.StartElement("root");
            Assert.Throws<InvalidOperationException>(() => w.WriteRawUtf8("<a x=\"1\" y=\"2\"/>"u8));
        }

        // Name length quota (UTF-16 code units): 4-char multi-byte name fits maxNameLength=4, 5-char fails.
        byte[] fourCharUtf8 = Encoding.UTF8.GetBytes("<\u00E9\u00E9\u00E9\u00E9/>"); // 8 UTF-8 bytes, 4 UTF-16 chars
        var nameOk = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(nameOk, maxDepth: 8, maxNameLength: 4, maxAttributes: 8, maxDocumentBytes: 4096))
        {
            w.StartElement("root");
            w.WriteRawUtf8(fourCharUtf8);
            w.EndElement();
            w.Complete();
        }
        Assert.Equal("<root><\u00E9\u00E9\u00E9\u00E9/></root>", Encoding.UTF8.GetString(nameOk.WrittenSpan));

        var nameFail = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(nameFail, maxDepth: 8, maxNameLength: 4, maxAttributes: 8, maxDocumentBytes: 4096))
        {
            w.StartElement("root");
            Assert.Throws<InvalidOperationException>(() => w.WriteRawUtf8("<abcde/>"u8));
        }

        // Document byte quota: rejects oversized fragment before writing anything to sink.
        var bytesFail = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(bytesFail, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 20, namespaceMode: true))
        {
            w.StartElement("root");
            int before = bytesFail.WrittenCount;
            Assert.Throws<InvalidOperationException>(() => w.WriteRawUtf8("<child>0123456789</child>"u8));
            Assert.Equal(before, bytesFail.WrittenCount);
        }
    }

    [Fact]
    public void WriteRawUtf8_SuccessiveRawBracketSplit_RejectsCDataEndAcrossRawCalls()
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 8, maxNameLength: 64, maxAttributes: 8, maxDocumentBytes: 4096, namespaceMode: true);
        writer.StartElement("root");
        writer.WriteRawUtf8("]"u8);
        writer.WriteRawUtf8("]"u8);
        int before = sink.WrittenCount;

        Assert.Throws<XmlProcessingException>(() => writer.WriteRawUtf8(">x"u8));
        Assert.Equal(before, sink.WrittenCount);
    }

    [Fact]
    public void WriteRawUtf8_MaxAttributesZero_AllowsAttributeFreeAndRejectsAnyAttribute()
    {
        var okSink = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(okSink, maxDepth: 8, maxNameLength: 64, maxAttributes: 0, maxDocumentBytes: 4096, namespaceMode: true))
        {
            w.StartElement("root");
            w.WriteRawUtf8("<a/>"u8);
            w.EndElement();
            w.Complete();
        }
        Assert.Equal("<root><a/></root>", Encoding.UTF8.GetString(okSink.WrittenSpan));

        var failRegular = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(failRegular, maxDepth: 8, maxNameLength: 64, maxAttributes: 0, maxDocumentBytes: 4096, namespaceMode: true))
        {
            w.StartElement("root");
            Assert.Throws<InvalidOperationException>(() => w.WriteRawUtf8("<a x=\"1\"/>"u8));
        }

        var failXmlns = new ArrayBufferWriter<byte>();
        using (var w = new Utf8XmlWriter(failXmlns, maxDepth: 8, maxNameLength: 64, maxAttributes: 0, maxDocumentBytes: 4096, namespaceMode: true))
        {
            w.StartElement("root");
            Assert.Throws<InvalidOperationException>(() => w.WriteRawUtf8("<a xmlns=\"urn:1\"/>"u8));
        }
    }

    [Fact]
    public void WriteRawUtf8_LongEscapedXmlnsUriAndWideAttributeList_Succeeds()
    {
        string longUri = "urn:long:" + new string('a', 600) + "&amp;tail";
        var attrs = new StringBuilder();
        for (int i = 0; i < 20; i++)
            attrs.Append(CultureInfo.InvariantCulture, $" a{i}=\"{i}\"");
        byte[] fragment = Encoding.UTF8.GetBytes($"<p:item xmlns:p=\"{longUri}\"{attrs} xml:lang=\"en\"><r>nested</r></p:item>");

        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 16, maxNameLength: 64, maxAttributes: 32, maxDocumentBytes: 16384, namespaceMode: true);
        writer.StartElement("root");
        writer.WriteRawUtf8(fragment);
        writer.EndElement();
        writer.Complete();

        Assert.Contains("<r>nested</r>", Encoding.UTF8.GetString(sink.WrittenSpan), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("<a xmlns=\"http://www.w3.org/2000/xmlns/\"/>")]
    [InlineData("<a xmlns:xml=\"urn:wrong\"/>")]
    [InlineData("<a xmlns:p=\"http://www.w3.org/XML/1998/namespace\"/>")]
    [InlineData("<a xmlns:xmlns=\"urn:1\"/>")]
    [InlineData("<a xmlns:p=\"urn:1\"><p:b/></a><p:c/>")]
    public void WriteRawUtf8_ReservedNamespaceOrOutOfScopeSibling_ThrowsXmlProcessingException(string fragment)
    {
        var sink = new ArrayBufferWriter<byte>();
        using var writer = new Utf8XmlWriter(sink, maxDepth: 16, maxNameLength: 64, maxAttributes: 16, maxDocumentBytes: 8192, namespaceMode: true);
        writer.StartElement("root");
        Assert.Throws<XmlProcessingException>(() => writer.WriteRawUtf8(Encoding.UTF8.GetBytes(fragment)));
    }
}
