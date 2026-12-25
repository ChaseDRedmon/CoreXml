using CoreXml.Dom;
using CoreXml.S1000D;
using Xunit;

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

    [Fact]
    public void Issue1316_S1000D_OversizedPattern_ThrowsLimitExceeded()
    {
        string oversized = new('a', 257);
        S1000DException ex = Assert.Throws<S1000DException>(() => ParseCodeAssert(oversized, "a", out _));
        Assert.Equal(S1000DFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("S1000D_PATTERN_TOO_LONG", ex.FailureCode);
    }

    [Theory]
    [InlineData("a{1025}")]
    [InlineData("a{1,1025}")]
    [InlineData("a{1025,}")]
    [InlineData("a{99999999999999999999}")]
    [InlineData("[[a].{10000000}")]
    [InlineData("[-[a].{10000000}")]
    [InlineData("[^-[a].{10000000}")]
    [InlineData("[!--[b].{10000000}")]
    [InlineData("[]a].{10000000}")]
    [InlineData("[^]a].{10000000}")]
    [InlineData("[a-[b]].{10000000}")]
    [InlineData(@"\c[a{10000000}]")]
    [InlineData(@"[\c\]a{10000000}]")]
    [InlineData("(?x)#[\na{10000000}\n#]")]
    [InlineData("(?x:#[\na{10000000}\n#])")]
    [InlineData("(?x:#[\na{10000000}\n#]\n)")]
    [InlineData("((a){50}){50}")]
    [InlineData("((a){300}){300}")]
    [InlineData("(((a){50}){50}){50}")]
    [InlineData("((a?){100}){100}")]
    [InlineData("((a){50}(?#comment)){50}")]
    [InlineData("(?x)((a) # comment\n {50}) {50}")]
    public void Issue1316_S1000D_OversizedQuantifier_ThrowsLimitExceeded(string pattern)
    {
        S1000DException ex = Assert.Throws<S1000DException>(() => ParseCodeAssert(pattern, "a", out _));
        Assert.Equal(S1000DFailureKind.LimitExceeded, ex.FailureKind);
        Assert.Equal("S1000D_PATTERN_QUANTIFIER_LIMIT", ex.FailureCode);
    }

    [Theory]
    [InlineData("[unclosed")]
    [InlineData("[]")]
    [InlineData("a(b")]
    [InlineData("a)b")]
    [InlineData("[a-[b]c]")]
    [InlineData(@"a\")]
    [InlineData(@"\c")]
    [InlineData(@"[\c]")]
    [InlineData(@"\p{Lu")]
    [InlineData("(?")]
    [InlineData("(?x")]
    public void Issue1316_S1000D_UnbalancedOrInvalidPattern_ThrowsInvalidApplicability(string pattern)
    {
        S1000DException ex = Assert.Throws<S1000DException>(() => ParseCodeAssert(pattern, "a", out _));
        Assert.Equal(S1000DFailureKind.InvalidApplicability, ex.FailureKind);
        Assert.Equal("S1000D_PATTERN_INVALID", ex.FailureCode);
    }

    [Fact]
    public void Issue1316_S1000D_BoundedValidPatterns_Succeed()
    {
        ApplicabilityNode node = ParseCodeAssert("^PN-[0-9]{4}$", "PN-1234", out ApplicabilityEvaluationOptions opts);
        Assert.True(ApplicabilityEvaluator.Evaluate(
            node,
            new Dictionary<(ApplicabilityPropertyType, string), string>
            {
                [(ApplicabilityPropertyType.ProductAttribute, "code")] = "PN-1234",
            },
            opts).IsApplicable);

        ApplicabilityNode subNode = ParseCodeAssert("^[a-z-[aeiou]]{1,8}$", "bcdf", out ApplicabilityEvaluationOptions subOpts);
        Assert.True(ApplicabilityEvaluator.Evaluate(
            subNode,
            new Dictionary<(ApplicabilityPropertyType, string), string>
            {
                [(ApplicabilityPropertyType.ProductAttribute, "code")] = "bcdf",
            },
            subOpts).IsApplicable);

        // Quantifier right at the upper limit (1024) is permitted.
        string exact1024 = new('x', 1024);
        ApplicabilityNode boundNode = ParseCodeAssert("^x{1024}$", exact1024, out ApplicabilityEvaluationOptions boundOpts);
        Assert.True(ApplicabilityEvaluator.Evaluate(
            boundNode,
            new Dictionary<(ApplicabilityPropertyType, string), string>
            {
                [(ApplicabilityPropertyType.ProductAttribute, "code")] = exact1024,
            },
            boundOpts).IsApplicable);

        // Valid (?x) ignore-whitespace comments and scoped options work without false positives.
        ApplicabilityNode wsNode = ParseCodeAssert("(?x)^ PN - [0-9]{4} # part number\n $", "PN-5678", out ApplicabilityEvaluationOptions wsOpts);
        Assert.True(ApplicabilityEvaluator.Evaluate(
            wsNode,
            new Dictionary<(ApplicabilityPropertyType, string), string>
            {
                [(ApplicabilityPropertyType.ProductAttribute, "code")] = "PN-5678",
            },
            wsOpts).IsApplicable);

        // Alternation takes the max branch (600 <= 1024) rather than summing mutually exclusive branches (600 + 600 = 1200 > 1024).
        string exact600 = new('x', 600);
        ApplicabilityNode altNode = ParseCodeAssert("^(?:x{600}|y{600})$", exact600, out ApplicabilityEvaluationOptions altOpts);
        Assert.True(ApplicabilityEvaluator.Evaluate(
            altNode,
            new Dictionary<(ApplicabilityPropertyType, string), string>
            {
                [(ApplicabilityPropertyType.ProductAttribute, "code")] = exact600,
            },
            altOpts).IsApplicable);
    }
}
