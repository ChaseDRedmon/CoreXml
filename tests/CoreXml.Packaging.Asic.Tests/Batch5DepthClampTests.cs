using CoreXml.Packaging.Asic;
using Xunit;

namespace CoreXml.Packaging.Asic.Tests;

public sealed class Batch5DepthClampTests
{
    [Fact]
    public void Issue1278_AsicLimits_MaxXmlDepth_ClampsTo1024()
    {
        var ok = new AsicLimits { MaxXmlDepth = 1024 };
        Assert.Equal(1024, ok.MaxXmlDepth);
        Assert.Throws<ArgumentOutOfRangeException>(() => new AsicLimits { MaxXmlDepth = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AsicLimits { MaxXmlDepth = -1 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AsicLimits { MaxXmlDepth = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new AsicLimits { MaxXmlDepth = int.MaxValue });
    }
}
