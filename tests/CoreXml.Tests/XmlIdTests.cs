using System.IO.Pipelines;
using System.Text;
using CoreXml;
using CoreXml.Dom;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

public sealed class XmlIdTests
{
    [TestCase("id1","id1",true)]
    [TestCase("  id1  ","id1",true)]
    [TestCase("\t\n id_2 \r\n","id_2",true)]
    [TestCase("a   b","a b",false)]
    [TestCase("","",false)]
    [TestCase("   \t\r\n  ","",false)]
    [TestCase("123bad","123bad",false)]
    [TestCase("p:local","p:local",false)]
    [TestCase("_valid.name-1","_valid.name-1",true)]
    [TestCase("\u00A0id","\u00A0id",false)] // Non-XML whitespace NBSP is NOT stripped per W3C xml:id §4
    public void XmlId_NormalizeAndValidate_MatchesW3cSpec(string raw, string expectedNormalized, bool expectedValid)
    {
        XmlId.Normalize(raw).ShouldBe(expectedNormalized);
        XmlId.IsValid(expectedNormalized.AsSpan()).ShouldBe(expectedValid);

        bool ok = XmlId.TryNormalizeAndValidate(raw.AsSpan(), out string? normalized);
        ok.ShouldBe(expectedValid);
        if (expectedValid)
            normalized.ShouldBe(expectedNormalized);
        else
            normalized.ShouldBeNull();
    }

    [Test]
    public void XmlDocument_StrictMode_AcceptsNormalizedUniqueIds_AndRejectsInvalidOrDuplicate()
    {
        const string validXml = "<doc>\n  <section xml:id=\"  sec-1  \"><p xml:id=\"\tpara_1\n\">Hello</p></section>\n  <section xml:id=\"&#x20;sec-2&#x20;\"><p xml:id=\"para_2\">World</p></section>\n</doc>";

        using (var doc = XmlDocument.Parse(validXml, new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Strict }))
        {
            doc.ValidateXmlIds().IsValid.ShouldBeTrue();
            doc.TryGetElementById("sec-1", out var sec1).ShouldBeTrue();
            sec1.LocalName.ShouldBe("section");
            sec1.GetXmlId().ShouldBe("sec-1");

            doc.TryGetElementById("para_1".AsSpan(), out var p1).ShouldBeTrue();
            p1.GetInnerText().ShouldBe("Hello");

            doc.TryGetElementById("para_2".AsSpan(), out var p2).ShouldBeTrue();
            p2.GetInnerText().ShouldBe("World");

            doc.TryGetElementById("missing", out _).ShouldBeFalse();
            doc.TryGetElementById(ReadOnlySpan<char>.Empty, out _).ShouldBeFalse();
        }

        // Non-NCName rejected in Strict mode.
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            XmlDocument.Parse("<doc><a xml:id=\"bad:colon\"/></doc>", new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Strict }));

        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            XmlDocument.Parse("<doc><a xml:id=\"two words\"/></doc>", new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Strict }));

        // Character reference &#x9; survives XML 1.0 §3.3.3 CDATA normalization and is NOT stripped by ID normalization -> invalid NCName.
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            XmlDocument.Parse("<doc><a xml:id=\"&#x9;bad\"/></doc>", new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Strict }));

        // Duplicate after normalization rejected in Strict mode.
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() =>
            XmlDocument.Parse("<doc><a xml:id=\"dup\"/><b xml:id=\"  dup  \"/></doc>", new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Strict }));
    }

    [Test]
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
            doc.TryGetElementById("first", out var first).ShouldBeTrue();
            first.LocalName.ShouldBe("a");
            first.GetInnerText().ShouldBe("A");
            doc.TryGetElementById("1invalid", out _).ShouldBeFalse();

            XmlIdValidationResult validation = doc.ValidateXmlIds();
            validation.IsValid.ShouldBeFalse();
            validation.Errors.Count.ShouldBe(3);
            validation.Errors[0].Kind.ShouldBe(XmlIdErrorKind.InvalidNCName);
            validation.Errors[0].Value.ShouldBe("1invalid");
            validation.Errors[1].Kind.ShouldBe(XmlIdErrorKind.DuplicateId);
            validation.Errors[1].Value.ShouldBe("first");
            validation.Errors[2].Kind.ShouldBe(XmlIdErrorKind.InvalidNCName);
            validation.Errors[2].Value.ShouldBe("has:colon");
        }
    }

    [Test]
    public async Task XmlDocument_ParseAsync_StreamAndPipe_PreserveOptions()
    {
        byte[] bytes = Encoding.UTF8.GetBytes("<root xml:base=\"https://example.org/a/\"><item xml:id=\"x1\">ok</item></root>");
        var opts = new XmlDocumentOptions { BaseUri = "https://example.org/", XmlIdMode = XmlIdProcessingMode.Strict };

        using (var ms = new MemoryStream(bytes))
        using (var doc = await XmlDocument.ParseAsync(ms, opts))
        {
            doc.BaseUri.ShouldBe("https://example.org/");
            doc.TryGetElementById("x1", out var item).ShouldBeTrue();
            item.ResolveBaseUri().ShouldBe("https://example.org/a/");
        }

        var pipe = new Pipe();
        await pipe.Writer.WriteAsync(bytes);
        await pipe.Writer.CompleteAsync();
        using (var doc = await XmlDocument.ParseAsync(pipe.Reader, opts))
        {
            doc.BaseUri.ShouldBe("https://example.org/");
            doc.TryGetElementById("x1", out var item).ShouldBeTrue();
            item.ResolveBaseUri().ShouldBe("https://example.org/a/");
        }
        await pipe.Reader.CompleteAsync();
    }
}
