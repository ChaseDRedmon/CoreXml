using CoreXml.XPath2;
using Xunit;

namespace CoreXml.XPath2.Tests;

public sealed class Batch5DepthClampTests
{
    [Fact]
    public void Issue1278_XmlXPath2Options_DepthClampsTo1024()
    {
        var ok = new XmlXPath2Options { MaxAstDepth = 1024, MaxEvaluationDepth = 1024 };
        Assert.Equal(1024, ok.MaxAstDepth);
        Assert.Equal(1024, ok.MaxEvaluationDepth);

        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlXPath2Options { MaxAstDepth = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlXPath2Options { MaxAstDepth = int.MaxValue });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlXPath2Options { MaxEvaluationDepth = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlXPath2Options { MaxEvaluationDepth = int.MaxValue });
    }
}
