using CoreXml.Geospatial.Gml;
using Xunit;

namespace CoreXml.Geospatial.Gml.Tests;

public sealed class Batch5DepthClampTests
{
    [Fact]
    public void Issue1278_GmlReferenceOptions_MaxDepth_ClampsTo1024()
    {
        var ok = new GmlReferenceOptions { MaxDepth = 1024 };
        Assert.Equal(1024, ok.MaxDepth);
        Assert.Throws<ArgumentOutOfRangeException>(() => new GmlReferenceOptions { MaxDepth = 0 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GmlReferenceOptions { MaxDepth = 1025 });
        Assert.Throws<ArgumentOutOfRangeException>(() => new GmlReferenceOptions { MaxDepth = int.MaxValue });
    }
}
