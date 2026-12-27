using CoreXml.Packaging.Asic;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Packaging.Asic.Tests;

public sealed class Batch5DepthClampTests
{
    [Test]
    public void Issue1278_AsicLimits_MaxXmlDepth_ClampsTo1024()
    {
        var ok = new AsicLimits { MaxXmlDepth = 1024 };
        ok.MaxXmlDepth.ShouldBe(1024);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new AsicLimits { MaxXmlDepth = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new AsicLimits { MaxXmlDepth = -1 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new AsicLimits { MaxXmlDepth = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new AsicLimits { MaxXmlDepth = int.MaxValue });
    }
}
