using System.Text;
using CoreXml.Manufacturing;
using Xunit;

namespace CoreXml.Manufacturing.Tests;

public sealed class Batch5DepthClampTests
{
    [Fact]
    public void Issue1278_StepXmlIndex_TraverseReferences_ClampsMaxDepthTo1024()
    {
        const string xml = "<uos xmlns=\"urn:example:step-xml-synthetic\"><data><product id=\"e1\"/></data></uos>";
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes(xml));
        using StepXmlIndex index = StepXmlReader.ReadStpx(ms);

        StepGraphTraversalResult ok = index.TraverseReferences("e1", maxDepth: 1024);
        Assert.Equal(1, ok.NodesVisited);

        Assert.Throws<ArgumentOutOfRangeException>(() => index.TraverseReferences("e1", maxDepth: 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => index.TraverseReferences("e1", maxDepth: 1025));
        Assert.Throws<ArgumentOutOfRangeException>(() => index.TraverseReferences("e1", maxDepth: int.MaxValue));
    }
}
