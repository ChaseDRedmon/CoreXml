using CoreXml;
using CoreXml.Dom;
using CoreXml.XPath;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.XPath.Tests;

public sealed class P28XPathBclTests
{
    [Test]
    public void XPathLexer_ScanLiteral_And_IdFunction_SplitAny_WorkAcrossBoundaries()
    {
        const string xml = "<root><a xml:id=\"i1\">One</a><b xml:id=\"i2\">Two</b><c xml:id=\"i3\">Three</c></root>";
        using XmlDocument doc = XmlDocument.Parse(xml, new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Index });
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);

        // Quoted string literal scanning (single and double quotes, long literals)
        string longLiteral = new string('z', 200);
        XmlXPathExpression.Compile($"'{longLiteral}'").EvaluateString(xdoc.RootNode).ShouldBe(longLiteral);
        XmlXPathExpression.Compile("\"hello 'world'\"").EvaluateString(xdoc.RootNode).ShouldBe("hello 'world'");
        ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() => XmlXPathExpression.Compile("'unterminated"));

        // id() with mixed XML whitespace runs (SP, HT, CR, LF) via SplitAny
        IReadOnlyList<XmlXPathNode> matched = XmlXPathExpression.Compile("id('  i3\t\r\n  i1   i3  ')").EvaluateNodeSet(xdoc.RootNode);
        matched.Count.ShouldBe(2);
        matched[0].StringValue.ShouldBe("One");
        matched[1].StringValue.ShouldBe("Three");
    }
}
