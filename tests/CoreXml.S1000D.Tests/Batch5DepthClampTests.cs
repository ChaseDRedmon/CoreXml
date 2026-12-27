using CoreXml.Dom;
using CoreXml.S1000D;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.S1000D.Tests;

public sealed class Batch5DepthClampTests
{
    [Test]
    public void Issue1278_ApplicabilityEvaluationOptions_MaxDepth_ClampsTo1024()
    {
        using XmlDocument doc = XmlDocument.Parse(
            "<applic><assert applicPropertyIdent='model' applicPropertyType='prodattr' applicPropertyValues='A'/></applic>");

        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            ApplicabilityEvaluator.ParseApplicElement(doc.RootElement, new ApplicabilityEvaluationOptions { MaxDepth = 1025 }));
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            ApplicabilityEvaluator.ParseApplicElement(doc.RootElement, new ApplicabilityEvaluationOptions { MaxDepth = int.MaxValue }));

        ApplicabilityNode node = ApplicabilityEvaluator.ParseApplicElement(
            doc.RootElement,
            new ApplicabilityEvaluationOptions { MaxDepth = 1024 });

        var assignments = new Dictionary<(ApplicabilityPropertyType, string), string>
        {
            [(ApplicabilityPropertyType.ProductAttribute, "model")] = "A",
        };
        ShouldlyTestExtensions.ShouldThrowExact<InvalidOperationException>(() =>
            ApplicabilityEvaluator.Evaluate(node, assignments, new ApplicabilityEvaluationOptions { MaxDepth = 1025 }));
        ApplicabilityEvaluator.Evaluate(node, assignments, new ApplicabilityEvaluationOptions { MaxDepth = 1024 }).IsApplicable.ShouldBeTrue();
    }
}
