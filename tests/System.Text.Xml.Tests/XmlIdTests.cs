using System.IO.Pipelines;
using System.Text;
using System.Text.Xml;
using System.Text.Xml.Dom;
using Xunit;

namespace SystemTextXml.Tests;

public sealed class XmlIdTests
{
    [Theory]
    [InlineData("id1", "id1", true)]
    [InlineData("  id1  ", "id1", true)]
    [InlineData("\t\n id_2 \r\n", "id_2", true)]
    [InlineData("a   b", "a b", false)]
    [InlineData("", "", false)]
    [InlineData("   \t\r\n  ", "", false)]
    [InlineData("123bad", "123bad", false)]
    [InlineData("p:local", "p:local", false)]
    [InlineData("_valid.name-1", "_valid.name-1", true)]
    [InlineData("\u00A0id", "\u00A0id", false)] // Non-XML whitespace NBSP is NOT stripped per W3C xml:id §4
    public void XmlId_NormalizeAndValidate_MatchesW3cSpec(string raw, string expectedNormalized, bool expectedValid)
    {
        Assert.Equal(expectedNormalized, XmlId.Normalize(raw));
        Assert.Equal(expectedValid, XmlId.IsValid(expectedNormalized.AsSpan()));

        bool ok = XmlId.TryNormalizeAndValidate(raw.AsSpan(), out string? normalized);
        Assert.Equal(expectedValid, ok);
        if (expectedValid)
            Assert.Equal(expectedNormalized, normalized);
        else
            Assert.Null(normalized);
    }

    [Fact]
    public void XmlDocument_StrictMode_AcceptsNormalizedUniqueIds_AndRejectsInvalidOrDuplicate()
    {
        const string validXml = "<doc>\n  <section xml:id=\"  sec-1  \"><p xml:id=\"\tpara_1\n\">Hello</p></section>\n  <section xml:id=\"&#x20;sec-2&#x20;\"><p xml:id=\"para_2\">World</p></section>\n</doc>";

        using (var doc = XmlDocument.Parse(validXml, new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Strict }))
        {
            Assert.True(doc.ValidateXmlIds().IsValid);
            Assert.True(doc.TryGetElementById("sec-1", out var sec1));
            Assert.Equal("section", sec1.LocalName);
            Assert.Equal("sec-1", sec1.GetXmlId());

            Assert.True(doc.TryGetElementById("para_1".AsSpan(), out var p1));
            Assert.Equal("Hello", p1.GetInnerText());

            Assert.True(doc.TryGetElementById("para_2".AsSpan(), out var p2));
            Assert.Equal("World", p2.GetInnerText());

            Assert.False(doc.TryGetElementById("missing", out _));
            Assert.False(doc.TryGetElementById(ReadOnlySpan<char>.Empty, out _));
        }

        // Non-NCName rejected in Strict mode.
        Assert.Throws<FormatException>(() =>
            XmlDocument.Parse("<doc><a xml:id=\"bad:colon\"/></doc>", new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Strict }));

        Assert.Throws<FormatException>(() =>
            XmlDocument.Parse("<doc><a xml:id=\"two words\"/></doc>", new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Strict }));

        // Character reference &#x9; survives XML 1.0 §3.3.3 CDATA normalization and is NOT stripped by ID normalization -> invalid NCName.
        Assert.Throws<FormatException>(() =>
            XmlDocument.Parse("<doc><a xml:id=\"&#x9;bad\"/></doc>", new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Strict }));

        // Duplicate after normalization rejected in Strict mode.
        Assert.Throws<FormatException>(() =>
            XmlDocument.Parse("<doc><a xml:id=\"dup\"/><b xml:id=\"  dup  \"/></doc>", new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Strict }));
    }

    [Fact]
    public void XmlDocument_IndexAndNoneModes_ReportNonFatalErrors_AndPreserveFirstOccurrence()
    {
        const string xml = """
            <doc>
              <a xml:id="first">A</a>
              <b xml:id="1invalid">B</b>
              <c xml:id="  first  ">C</c>
              <d xml:id="has:colon">D</d>
            </doc>
            """;

        foreach (XmlIdProcessingMode mode in new[] { XmlIdProcessingMode.Index, XmlIdProcessingMode.None })
        {
            using var doc = XmlDocument.Parse(xml, new XmlDocumentOptions { XmlIdMode = mode });

            // First valid occurrence wins TryGetElementById.
            Assert.True(doc.TryGetElementById("first", out var first));
            Assert.Equal("a", first.LocalName);
            Assert.Equal("A", first.GetInnerText());
            Assert.False(doc.TryGetElementById("1invalid", out _));

            XmlIdValidationResult validation = doc.ValidateXmlIds();
            Assert.False(validation.IsValid);
            Assert.Equal(3, validation.Errors.Count);
            Assert.Equal(XmlIdErrorKind.InvalidNCName, validation.Errors[0].Kind);
            Assert.Equal("1invalid", validation.Errors[0].Value);
            Assert.Equal(XmlIdErrorKind.DuplicateId, validation.Errors[1].Kind);
            Assert.Equal("first", validation.Errors[1].Value);
            Assert.Equal(XmlIdErrorKind.InvalidNCName, validation.Errors[2].Kind);
            Assert.Equal("has:colon", validation.Errors[2].Value);
        }
    }

    [Fact]
    public async Task XmlDocument_ParseAsync_StreamAndPipe_PreserveOptions()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<root xml:base=\"https://example.org/a/\"><item xml:id=\"x1\">ok</item></root>");
        var opts = new XmlDocumentOptions { BaseUri = "https://example.org/", XmlIdMode = XmlIdProcessingMode.Strict };

        using (var ms = new MemoryStream(bytes))
        using (var doc = await XmlDocument.ParseAsync(ms, opts))
        {
            Assert.Equal("https://example.org/", doc.BaseUri);
            Assert.True(doc.TryGetElementById("x1", out var item));
            Assert.Equal("https://example.org/a/", item.ResolveBaseUri());
        }

        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(bytes);
        await pipe.Writer.CompleteAsync();
        using (var doc = await XmlDocument.ParseAsync(pipe.Reader, opts))
        {
            Assert.Equal("https://example.org/", doc.BaseUri);
            Assert.True(doc.TryGetElementById("x1", out var item));
            Assert.Equal("https://example.org/a/", item.ResolveBaseUri());
        }
        await pipe.Reader.CompleteAsync();
    }
}
