using System.Text.Xml;
using System.Text.Xml.Dom;
using System.Text.Xml.XPath;
using Xunit;

namespace SystemTextXml.XPath.Tests;

public sealed class P28XPathBclTests
{
    [Fact]
    public void XPathLexer_ScanLiteral_And_IdFunction_SplitAny_WorkAcrossBoundaries()
    {
        const string xml = "<root><a xml:id=\"i1\">One</a><b xml:id=\"i2\">Two</b><c xml:id=\"i3\">Three</c></root>";
        using XmlDocument doc = XmlDocument.Parse(xml, new XmlDocumentOptions { XmlIdMode = XmlIdProcessingMode.Index });
        XmlXPathDocument xdoc = XmlXPathDocument.Create(doc);

        // Quoted string literal scanning (single and double quotes, long literals)
        string longLiteral = new string('z', 200);
        Assert.Equal(longLiteral, XmlXPathExpression.Compile($"'{longLiteral}'").EvaluateString(xdoc.RootNode));
        Assert.Equal("hello 'world'", XmlXPathExpression.Compile("\"hello 'world'\"").EvaluateString(xdoc.RootNode));
        Assert.Throws<XmlXPathException>(() => XmlXPathExpression.Compile("'unterminated"));

        // id() with mixed XML whitespace runs (SP, HT, CR, LF) via SplitAny
        IReadOnlyList<XmlXPathNode> matched = XmlXPathExpression.Compile("id('  i3\t\r\n  i1   i3  ')").EvaluateNodeSet(xdoc.RootNode);
        Assert.Equal(2, matched.Count);
        Assert.Equal("One", matched[0].StringValue);
        Assert.Equal("Three", matched[1].StringValue);
    }
}
