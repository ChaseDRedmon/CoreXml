using CoreXml.BuildTools;
using Xunit;

namespace CoreXml.BuildTools.Tests;

public sealed class Batch5DepthClampTests
{
    [Fact]
    public void Issue1278_MavenInterpolationOptions_MaxDepth_ClampsTo1024()
    {
        var ok = new MavenInterpolationOptions { MaxDepth = 1024 };
        Assert.Equal(1024, ok.MaxDepth);
        Assert.Throws<ArgumentOutOfRangeException>(() => new MavenInterpolationOptions { MaxDepth = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new MavenInterpolationOptions { MaxDepth = int.MaxValue });
    }
}
