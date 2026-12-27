using CoreXml.Geospatial.Gml;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Geospatial.Gml.Tests;

public sealed class Batch5DepthClampTests
{
    [Test]
    public void Issue1278_GmlReferenceOptions_MaxDepth_ClampsTo1024()
    {
        var ok = new GmlReferenceOptions { MaxDepth = 1024 };
        ok.MaxDepth.ShouldBe(1024);
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new GmlReferenceOptions { MaxDepth = 0 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new GmlReferenceOptions { MaxDepth = 1025 });
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => new GmlReferenceOptions { MaxDepth = int.MaxValue });
    }
}
