using System.Text;
using CoreXml;
using CoreXml.Trivia;
using Xunit;

namespace CoreXml.Trivia.Tests;

public sealed class Med1TriviaHardeningTests
{
    // ---- #1305: Leading U+FEFF rejected on string Parse & HasUtf8Bom never true from string ----

    [Fact]
    public void ParseString_RejectsLeadingUfeff_AndNeverSetsHasUtf8Bom()
    {
        Assert.Throws<FormatException>(() => XmlTriviaDocument.Parse("\uFEFF<r/>"));
        Assert.Throws<FormatException>(() => XmlTriviaDocument.Parse("\uFEFF<?xml version=\"1.0\"?><r/>"));

        XmlTriviaDocument fromString = XmlTriviaDocument.Parse("<r/>");
        Assert.False(fromString.HasUtf8Bom);

        byte[] utf8Bom = [0xEF, 0xBB, 0xBF, .. "<r/>"u8];
        XmlTriviaDocument fromBytes = XmlTriviaDocument.Parse(utf8Bom);
        Assert.True(fromBytes.HasUtf8Bom);
    }

    // ---- #1307: Reject <?xml version="1.1"?> under default XmlVersion.Xml10 ----

    [Fact]
    public void Parse_Xml11DeclarationUnderXml10_Rejected_AndAllowedUnderXml11()
    {
        const string xml11 = "<?xml version=\"1.1\"?><r/>";
        Assert.Throws<NotSupportedException>(() => XmlTriviaDocument.Parse(xml11));
        Assert.Throws<NotSupportedException>(() => XmlTriviaDocument.Parse(Encoding.UTF8.GetBytes(xml11)));

        var xml11Opts = new XmlTriviaOptions { XmlVersion = XmlVersion.Xml11 };
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(xml11, xml11Opts);
        Assert.Equal("1.1", doc.Declaration!.Version);
    }

    // ---- #1310: Strict QName and W3C Namespaces validation in XmlSpanPatcher.SetAttribute ----

    [Theory]
    [InlineData(":foo")]
    [InlineData("foo:")]
    [InlineData("a:b:c")]
    [InlineData(":")]
    [InlineData("foo::bar")]
    [InlineData("xmlns:")]
    [InlineData("xmlns:a:b")]
    public void SetAttribute_RejectsInvalidQNameSyntax(string badName)
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<r/>");
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).SetAttribute(doc.Root, badName, "v"));
    }

    [Theory]
    [InlineData("xmlns:xmlns", "urn:bad")]
    [InlineData("xmlns:xmlns", "http://www.w3.org/2000/xmlns/")]
    [InlineData("xmlns:p", "http://www.w3.org/2000/xmlns/")]
    [InlineData("xmlns", "http://www.w3.org/2000/xmlns/")]
    [InlineData("xmlns", "http://www.w3.org/XML/1998/namespace")]
    [InlineData("xmlns:xml", "urn:wrong")]
    [InlineData("xmlns:xml", "")]
    [InlineData("xmlns:p", "http://www.w3.org/XML/1998/namespace")]
    [InlineData("xmlns:p", "")]
    public void SetAttribute_Xml10_RejectsReservedNamespaceViolations(string name, string value)
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<r/>");
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).SetAttribute(doc.Root, name, value));
    }

    [Fact]
    public void ReplaceAndUpdateExistingNamespaceDeclaration_EnforcesReservedNamespaceRules()
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<r xmlns:p=\"urn:one\" xmlns=\"urn:def\"/>");
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).SetAttribute(doc.Root, "xmlns:p", ""));
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).SetAttribute(doc.Root, "xmlns:p", "http://www.w3.org/XML/1998/namespace"));
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).SetAttribute(doc.Root, "xmlns", "http://www.w3.org/2000/xmlns/"));
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc).ReplaceAttributeValue(doc.Root.GetAttribute("xmlns:p")!, ""));
    }

    [Fact]
    public void SetAttribute_AcceptsValidQNamesAndDeclarations_IncludingXml11PrefixUnbinding()
    {
        XmlTriviaDocument doc10 = XmlTriviaDocument.Parse("<r/>");
        string patched10 = new XmlSpanPatcher(doc10)
            .SetAttribute(doc10.Root, "xmlns", "")
            .SetAttribute(doc10.Root, "xmlns:p", "urn:p")
            .SetAttribute(doc10.Root, "xmlns:xml", "http://www.w3.org/XML/1998/namespace")
            .SetAttribute(doc10.Root, "p:attr", "1")
            .ToXmlString();
        Assert.Contains("xmlns:p=\"urn:p\"", patched10, StringComparison.Ordinal);
        Assert.Contains("p:attr=\"1\"", patched10, StringComparison.Ordinal);

        var xml11Opts = new XmlTriviaOptions { XmlVersion = XmlVersion.Xml11 };
        XmlTriviaDocument doc11 = XmlTriviaDocument.Parse("<?xml version=\"1.1\"?><p:r xmlns:p=\"urn:p\"><c/></p:r>", xml11Opts);
        string patched11 = new XmlSpanPatcher(doc11)
            .SetAttribute(doc11.Root.Element("c")!, "xmlns:p", "")
            .ToXmlString();
        Assert.Contains("<c xmlns:p=\"\"/>", patched11, StringComparison.Ordinal);

        // XML 1.1 still forbids xmlns:xml="" and xmlns:xmlns="urn:bad".
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc11).SetAttribute(doc11.Root.Element("c")!, "xmlns:xml", ""));
        Assert.Throws<FormatException>(() => new XmlSpanPatcher(doc11).SetAttribute(doc11.Root.Element("c")!, "xmlns:xmlns", "urn:bad"));
    }
}
