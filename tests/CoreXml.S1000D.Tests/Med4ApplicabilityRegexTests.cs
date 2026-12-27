using CoreXml.Dom;
using CoreXml.S1000D;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.S1000D.Tests;

public sealed class Med4ApplicabilityRegexTests
{
    private static ApplicabilityNode ParseCodeAssert(string pattern, string value, out ApplicabilityEvaluationOptions options)
    {
        var act = new ActTable(new Dictionary<string, ActPropertyDefinition>(StringComparer.Ordinal)
        {
            ["code"] = new("code", [], pattern),
        });
        options = new ApplicabilityEvaluationOptions { Act = act };
        using XmlDocument doc = XmlDocument.Parse(
            $"<applic><assert applicPropertyIdent=\"code\" applicPropertyType=\"prodattr\" applicPropertyValues=\"{value}\"/></applic>");
        return ApplicabilityEvaluator.ParseApplicElement(doc.RootElement, options);
    }

    [Test]
    public void Issue1316_S1000D_OversizedPattern_ThrowsLimitExceeded()
    {
        string oversized = new('a', 257);
        S1000DException ex = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => ParseCodeAssert(oversized, "a", out _));
        ex.FailureKind.ShouldBe(S1000DFailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("S1000D_PATTERN_TOO_LONG");
    }
    [TestCase("a{1025}")]
    [TestCase("a{1,1025}")]
    [TestCase("a{1025,}")]
    [TestCase("a{99999999999999999999}")]
    [TestCase("[[a].{10000000}")]
    [TestCase("[-[a].{10000000}")]
    [TestCase("[^-[a].{10000000}")]
    [TestCase("[!--[b].{10000000}")]
    [TestCase("[]a].{10000000}")]
    [TestCase("[^]a].{10000000}")]
    [TestCase("[a-[b]].{10000000}")]
    [TestCase(@"\c[a{10000000}]")]
    [TestCase(@"[\c\]a{10000000}]")]
    [TestCase("(?x)#[\na{10000000}\n#]")]
    [TestCase("(?x:#[\na{10000000}\n#])")]
    [TestCase("(?x:#[\na{10000000}\n#]\n)")]
    [TestCase("((a){50}){50}")]
    [TestCase("((a){300}){300}")]
    [TestCase("(((a){50}){50}){50}")]
    [TestCase("((a?){100}){100}")]
    [TestCase("((a){50}(?#comment)){50}")]
    [TestCase("(?x)((a) # comment\n {50}) {50}")]
    public void Issue1316_S1000D_OversizedQuantifier_ThrowsLimitExceeded(string pattern)
    {
        S1000DException ex = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => ParseCodeAssert(pattern, "a", out _));
        ex.FailureKind.ShouldBe(S1000DFailureKind.LimitExceeded);
        ex.FailureCode.ShouldBe("S1000D_PATTERN_QUANTIFIER_LIMIT");
    }
    [TestCase("[unclosed")]
    [TestCase("[]")]
    [TestCase("a(b")]
    [TestCase("a)b")]
    [TestCase("[a-[b]c]")]
    [TestCase(@"a\")]
    [TestCase(@"\c")]
    [TestCase(@"[\c]")]
    [TestCase(@"\p{Lu")]
    [TestCase("(?")]
    [TestCase("(?x")]
    public void Issue1316_S1000D_UnbalancedOrInvalidPattern_ThrowsInvalidApplicability(string pattern)
    {
        S1000DException ex = ShouldlyTestExtensions.ShouldThrowExact<S1000DException>(() => ParseCodeAssert(pattern, "a", out _));
        ex.FailureKind.ShouldBe(S1000DFailureKind.InvalidApplicability);
        ex.FailureCode.ShouldBe("S1000D_PATTERN_INVALID");
    }

    [Test]
    public void Issue1316_S1000D_BoundedValidPatterns_Succeed()
    {
        ApplicabilityNode node = ParseCodeAssert("^PN-[0-9]{4}$", "PN-1234", out ApplicabilityEvaluationOptions opts);
        ApplicabilityEvaluator.Evaluate(
            node,
            new Dictionary<(ApplicabilityPropertyType, string), string>
            {
                [(ApplicabilityPropertyType.ProductAttribute, "code")] = "PN-1234",
            },
            opts).IsApplicable.ShouldBeTrue();

        ApplicabilityNode subNode = ParseCodeAssert("^[a-z-[aeiou]]{1,8}$", "bcdf", out ApplicabilityEvaluationOptions subOpts);
        ApplicabilityEvaluator.Evaluate(
            subNode,
            new Dictionary<(ApplicabilityPropertyType, string), string>
            {
                [(ApplicabilityPropertyType.ProductAttribute, "code")] = "bcdf",
            },
            subOpts).IsApplicable.ShouldBeTrue();

        // Quantifier right at the upper limit (1024) is permitted.
        string exact1024 = new('x', 1024);
        ApplicabilityNode boundNode = ParseCodeAssert("^x{1024}$", exact1024, out ApplicabilityEvaluationOptions boundOpts);
        ApplicabilityEvaluator.Evaluate(
            boundNode,
            new Dictionary<(ApplicabilityPropertyType, string), string>
            {
                [(ApplicabilityPropertyType.ProductAttribute, "code")] = exact1024,
            },
            boundOpts).IsApplicable.ShouldBeTrue();

        // Valid (?x) ignore-whitespace comments and scoped options work without false positives.
        ApplicabilityNode wsNode = ParseCodeAssert("(?x)^ PN - [0-9]{4} # part number\n $", "PN-5678", out ApplicabilityEvaluationOptions wsOpts);
        ApplicabilityEvaluator.Evaluate(
            wsNode,
            new Dictionary<(ApplicabilityPropertyType, string), string>
            {
                [(ApplicabilityPropertyType.ProductAttribute, "code")] = "PN-5678",
            },
            wsOpts).IsApplicable.ShouldBeTrue();

        // Alternation takes the max branch (600 <= 1024) rather than summing mutually exclusive branches (600 + 600 = 1200 > 1024).
        string exact600 = new('x', 600);
        ApplicabilityNode altNode = ParseCodeAssert("^(?:x{600}|y{600})$", exact600, out ApplicabilityEvaluationOptions altOpts);
        ApplicabilityEvaluator.Evaluate(
            altNode,
            new Dictionary<(ApplicabilityPropertyType, string), string>
            {
                [(ApplicabilityPropertyType.ProductAttribute, "code")] = exact600,
            },
            altOpts).IsApplicable.ShouldBeTrue();
    }
}
