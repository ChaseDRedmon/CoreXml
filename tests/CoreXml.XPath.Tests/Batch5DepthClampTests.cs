using CoreXml.XPath;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.XPath.Tests;

public sealed class Batch5DepthClampTests
{
    [Test]
    public void Issue1278_XmlXPathOptions_DepthClampsTo1024()
    {
        var ok = new XmlXPathOptions { MaxAstDepth = 1024, MaxEvaluationDepth = 1024 };
        ok.MaxAstDepth.ShouldBe(1024);
        ok.MaxEvaluationDepth.ShouldBe(1024);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlXPathOptions { MaxAstDepth = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlXPathOptions { MaxAstDepth = int.MaxValue });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlXPathOptions { MaxEvaluationDepth = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlXPathOptions { MaxEvaluationDepth = int.MaxValue });
    }
}
