using CoreXml.BuildTools;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.BuildTools.Tests;

public sealed class Batch5DepthClampTests
{
    [Test]
    public void Issue1278_MavenInterpolationOptions_MaxDepth_ClampsTo1024()
    {
        var ok = new MavenInterpolationOptions { MaxDepth = 1024 };
        ok.MaxDepth.ShouldBe(1024);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new MavenInterpolationOptions { MaxDepth = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new MavenInterpolationOptions { MaxDepth = int.MaxValue });
    }
}
