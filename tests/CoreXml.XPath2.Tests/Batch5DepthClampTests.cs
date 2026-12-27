using CoreXml.XPath2;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.XPath2.Tests;

public sealed class Batch5DepthClampTests
{
    [Test]
    public void Issue1278_XmlXPath2Options_DepthClampsTo1024()
    {
        var ok = new XmlXPath2Options { MaxAstDepth = 1024, MaxEvaluationDepth = 1024 };
        ok.MaxAstDepth.ShouldBe(1024);
        ok.MaxEvaluationDepth.ShouldBe(1024);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlXPath2Options { MaxAstDepth = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlXPath2Options { MaxAstDepth = int.MaxValue });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlXPath2Options { MaxEvaluationDepth = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new XmlXPath2Options { MaxEvaluationDepth = int.MaxValue });
    }
}
