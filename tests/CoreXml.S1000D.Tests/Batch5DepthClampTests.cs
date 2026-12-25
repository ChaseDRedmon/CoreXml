using CoreXml.Dom;
using CoreXml.S1000D;
using Xunit;

namespace CoreXml.S1000D.Tests;

public sealed class Batch5DepthClampTests
{
    [Fact]
    public void Issue1278_ApplicabilityEvaluationOptions_MaxDepth_ClampsTo1024()
    {
        using XmlDocument doc = XmlDocument.Parse(
            "<applic><assert applicPropertyIdent='model' applicPropertyType='prodattr' applicPropertyValues='A'/></applic>");

        Assert.Throws<InvalidOperationException>(() =>
            ApplicabilityEvaluator.ParseApplicElement(doc.RootElement, new ApplicabilityEvaluationOptions { MaxDepth = 1025 }));
        Assert.Throws<InvalidOperationException>(() =>
            ApplicabilityEvaluator.ParseApplicElement(doc.RootElement, new ApplicabilityEvaluationOptions { MaxDepth = int.MaxValue }));

        ApplicabilityNode node = ApplicabilityEvaluator.ParseApplicElement(
            doc.RootElement,
            new ApplicabilityEvaluationOptions { MaxDepth = 1024 });

        var assignments = new Dictionary<(ApplicabilityPropertyType, string), string>
        {
            [(ApplicabilityPropertyType.ProductAttribute, "model")] = "A",
        };
        Assert.Throws<InvalidOperationException>(() =>
            ApplicabilityEvaluator.Evaluate(node, assignments, new ApplicabilityEvaluationOptions { MaxDepth = 1025 }));
        Assert.True(ApplicabilityEvaluator.Evaluate(node, assignments, new ApplicabilityEvaluationOptions { MaxDepth = 1024 }).IsApplicable);
    }
}
