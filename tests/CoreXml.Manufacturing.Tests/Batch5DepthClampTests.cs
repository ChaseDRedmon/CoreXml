using System.Text;
using CoreXml.Manufacturing;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Manufacturing.Tests;

public sealed class Batch5DepthClampTests
{
    [Test]
    public void Issue1278_StepXmlIndex_TraverseReferences_ClampsMaxDepthTo1024()
    {
        const string xml = "<uos xmlns=\"urn:example:step-xml-synthetic\"><data><product id=\"e1\"/></data></uos>";
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using StepXmlIndex index = StepXmlReader.ReadStpx(ms);

        StepGraphTraversalResult ok = index.TraverseReferences("e1", maxDepth: 1024);
        ok.NodesVisited.ShouldBe(1);

        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => index.TraverseReferences("e1", maxDepth: 0));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => index.TraverseReferences("e1", maxDepth: 1025));
        ShouldlyTestExtensions.ShouldThrowExact<ArgumentOutOfRangeException>(() => index.TraverseReferences("e1", maxDepth: int.MaxValue));
    }
}
