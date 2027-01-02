using CoreXml.Dom;
using CoreXml.TestSupport;
using CoreXml.XPath;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.XPath2.Tests;

[TestFixture]
public sealed class XPath2FailurePathTests
{
    private static readonly XmlDocument s_doc = XmlDocument.Parse("<root/>"u8);

    [Test]
    public void DoubleIDivOverflow_ThrowsXmlXPathExceptionFoar0002()
    {
        XmlXPathDocument xpathDoc = XmlXPathDocument.Create(s_doc);
        XmlXPath2Expression expr = XmlXPath2Expression.Compile("1e30 idiv 1e0");
        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            expr.Evaluate(xpathDoc.RootNode));
        ex.FailureCode.ShouldBe("FOAR0002");
    }

    [Test]
    public void NormalizeUnicode_UnpairedSurrogate_ThrowsXmlXPathExceptionFoch0003()
    {
        XmlXPathDocument xpathDoc = XmlXPathDocument.Create(s_doc);
        XmlXPath2Expression expr = XmlXPath2Expression.Compile("normalize-unicode($s, 'NFC')");
        var ctx = new XmlXPath2Context();
        ctx.SetVariable("s", XdmSequence.Singleton(XdmItem.FromString("bad" + '\uD800' + "surrogate")));

        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            expr.Evaluate(xpathDoc.RootNode, ctx));
        ex.FailureCode.ShouldBe("FOCH0003");
    }

    [Test]
    public void DaysFromDuration_Overflow_ThrowsXmlXPathExceptionFoar0002()
    {
        XmlXPathDocument xpathDoc = XmlXPathDocument.Create(s_doc);
        XmlXPath2Expression expr = XmlXPath2Expression.Compile("days-from-duration($d)");
        var ctx = new XmlXPath2Context();
        ctx.SetVariable("d", XdmSequence.Singleton(XdmItem.FromDuration(new XdmDuration(0, decimal.MaxValue, XdmAtomicType.DayTimeDuration))));

        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            expr.Evaluate(xpathDoc.RootNode, ctx));
        ex.FailureCode.ShouldBe("FOAR0002");
    }

    [Test]
    public void FnError_EmptyErrorCode_DefaultsToFoer0000WithoutArgumentException()
    {
        XmlXPathDocument xpathDoc = XmlXPathDocument.Create(s_doc);
        XmlXPath2Expression expr = XmlXPath2Expression.Compile("error('', 'custom message')");

        XmlXPathException ex = ShouldlyTestExtensions.ShouldThrowExact<XmlXPathException>(() =>
            expr.Evaluate(xpathDoc.RootNode));
        ex.FailureCode.ShouldBe("FOER0000");
    }
}
