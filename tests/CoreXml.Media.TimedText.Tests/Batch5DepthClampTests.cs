using CoreXml.Media.TimedText;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Media.TimedText.Tests;

public sealed class Batch5DepthClampTests
{
    [Test]
    public void Issue1278_TtmlOptions_DepthClampsTo1024()
    {
        var ok = new TtmlOptions { MaxDepth = 1024, MaxStyleChainDepth = 1024 };
        ok.MaxDepth.ShouldBe(1024);
        ok.MaxStyleChainDepth.ShouldBe(1024);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new TtmlOptions { MaxDepth = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new TtmlOptions { MaxDepth = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new TtmlOptions { MaxDepth = int.MaxValue });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new TtmlOptions { MaxStyleChainDepth = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new TtmlOptions { MaxStyleChainDepth = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new TtmlOptions { MaxStyleChainDepth = int.MaxValue });
    }
}
