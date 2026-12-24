using CoreXml.Media.TimedText;
using Xunit;

namespace CoreXml.Media.TimedText.Tests;

public sealed class Batch5DepthClampTests
{
    [Fact]
    public void Issue1278_TtmlOptions_DepthClampsTo1024()
    {
        var ok = new TtmlOptions { MaxDepth = 1024, MaxStyleChainDepth = 1024 };
        Assert.Equal(1024, ok.MaxDepth);
        Assert.Equal(1024, ok.MaxStyleChainDepth);

        Assert.Throws<ArgumentOutOfRangeException>(() => new TtmlOptions { MaxDepth = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TtmlOptions { MaxDepth = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TtmlOptions { MaxDepth = int.MaxValue });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TtmlOptions { MaxStyleChainDepth = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TtmlOptions { MaxStyleChainDepth = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new TtmlOptions { MaxStyleChainDepth = int.MaxValue });
    }
}
