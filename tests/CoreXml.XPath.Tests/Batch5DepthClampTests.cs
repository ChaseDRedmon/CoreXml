using CoreXml.XPath;
using Xunit;

namespace CoreXml.XPath.Tests;

public sealed class Batch5DepthClampTests
{
    [Fact]
    public void Issue1278_XmlXPathOptions_DepthClampsTo1024()
    {
        var ok = new XmlXPathOptions { MaxAstDepth = 1024, MaxEvaluationDepth = 1024 };
        Assert.Equal(1024, ok.MaxAstDepth);
        Assert.Equal(1024, ok.MaxEvaluationDepth);

        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlXPathOptions { MaxAstDepth = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlXPathOptions { MaxAstDepth = int.MaxValue });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlXPathOptions { MaxEvaluationDepth = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new XmlXPathOptions { MaxEvaluationDepth = int.MaxValue });
    }
}
