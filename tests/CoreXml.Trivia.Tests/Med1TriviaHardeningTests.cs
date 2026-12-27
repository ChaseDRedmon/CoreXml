using System.Text;
using CoreXml;
using CoreXml.Trivia;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Trivia.Tests;

public sealed class Med1TriviaHardeningTests
{
    // ---- #1305: Leading U+FEFF rejected on string Parse & HasUtf8Bom never true from string ----

    [Test]
    public void ParseString_RejectsLeadingUfeff_AndNeverSetsHasUtf8Bom()
    {
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlTriviaDocument.Parse("\uFEFF<r/>"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => XmlTriviaDocument.Parse("\uFEFF<?xml version=\"1.0\"?><r/>"));

        XmlTriviaDocument fromString = XmlTriviaDocument.Parse("<r/>");
        fromString.HasUtf8Bom.ShouldBeFalse();

        byte[] utf8Bom = [0xEF, 0xBB, 0xBF, .. "<r/>"u8];
        XmlTriviaDocument fromBytes = XmlTriviaDocument.Parse(utf8Bom);
        fromBytes.HasUtf8Bom.ShouldBeTrue();
    }

    // ---- #1307: Reject <?xml version="1.1"?> under default XmlVersion.Xml10 ----

    [Test]
    public void Parse_Xml11DeclarationUnderXml10_Rejected_AndAllowedUnderXml11()
    {
        const string xml11 = "<?xml version=\"1.1\"?><r/>";
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlTriviaDocument.Parse(xml11));
        ShouldlyTestExtensions.ShouldThrowExact<NotSupportedException>(() => XmlTriviaDocument.Parse(Encoding.UTF8.GetBytes(xml11)));

        var xml11Opts = new XmlTriviaOptions { XmlVersion = XmlVersion.Xml11 };
        XmlTriviaDocument doc = XmlTriviaDocument.Parse(xml11, xml11Opts);
        doc.Declaration!.Version.ShouldBe("1.1");
    }
    [TestCase(":foo")]
    [TestCase("foo:")]
    [TestCase("a:b:c")]
    [TestCase(":")]
    [TestCase("foo::bar")]
    [TestCase("xmlns:")]
    [TestCase("xmlns:a:b")]
    public void SetAttribute_RejectsInvalidQNameSyntax(string badName)
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<r/>");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).SetAttribute(doc.Root, badName, "v"));
    }
    [TestCase("xmlns:xmlns","urn:bad")]
    [TestCase("xmlns:xmlns","http://www.w3.org/2000/xmlns/")]
    [TestCase("xmlns:p","http://www.w3.org/2000/xmlns/")]
    [TestCase("xmlns","http://www.w3.org/2000/xmlns/")]
    [TestCase("xmlns","http://www.w3.org/XML/1998/namespace")]
    [TestCase("xmlns:xml","urn:wrong")]
    [TestCase("xmlns:xml","")]
    [TestCase("xmlns:p","http://www.w3.org/XML/1998/namespace")]
    [TestCase("xmlns:p","")]
    public void SetAttribute_Xml10_RejectsReservedNamespaceViolations(string name, string value)
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<r/>");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).SetAttribute(doc.Root, name, value));
    }

    [Test]
    public void ReplaceAndUpdateExistingNamespaceDeclaration_EnforcesReservedNamespaceRules()
    {
        XmlTriviaDocument doc = XmlTriviaDocument.Parse("<r xmlns:p=\"urn:one\" xmlns=\"urn:def\"/>");
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).SetAttribute(doc.Root, "xmlns:p", ""));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).SetAttribute(doc.Root, "xmlns:p", "http://www.w3.org/XML/1998/namespace"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).SetAttribute(doc.Root, "xmlns", "http://www.w3.org/2000/xmlns/"));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc).ReplaceAttributeValue(doc.Root.GetAttribute("xmlns:p")!, ""));
    }

    [Test]
    public void SetAttribute_AcceptsValidQNamesAndDeclarations_IncludingXml11PrefixUnbinding()
    {
        XmlTriviaDocument doc10 = XmlTriviaDocument.Parse("<r/>");
        string patched10 = new XmlSpanPatcher(doc10)
            .SetAttribute(doc10.Root, "xmlns", "")
            .SetAttribute(doc10.Root, "xmlns:p", "urn:p")
            .SetAttribute(doc10.Root, "xmlns:xml", "http://www.w3.org/XML/1998/namespace")
            .SetAttribute(doc10.Root, "p:attr", "1")
            .ToXmlString();
        patched10.ShouldContain("xmlns:p=\"urn:p\"",Shouldly.Case.Sensitive);
        patched10.ShouldContain("p:attr=\"1\"",Shouldly.Case.Sensitive);

        var xml11Opts = new XmlTriviaOptions { XmlVersion = XmlVersion.Xml11 };
        XmlTriviaDocument doc11 = XmlTriviaDocument.Parse("<?xml version=\"1.1\"?><p:r xmlns:p=\"urn:p\"><c/></p:r>", xml11Opts);
        string patched11 = new XmlSpanPatcher(doc11)
            .SetAttribute(doc11.Root.Element("c")!, "xmlns:p", "")
            .ToXmlString();
        patched11.ShouldContain("<c xmlns:p=\"\"/>",Shouldly.Case.Sensitive);

        // XML 1.1 still forbids xmlns:xml="" and xmlns:xmlns="urn:bad".
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc11).SetAttribute(doc11.Root.Element("c")!, "xmlns:xml", ""));
        ShouldlyTestExtensions.ShouldThrowExact<FormatException>(() => new XmlSpanPatcher(doc11).SetAttribute(doc11.Root.Element("c")!, "xmlns:xmlns", "urn:bad"));
    }
}
