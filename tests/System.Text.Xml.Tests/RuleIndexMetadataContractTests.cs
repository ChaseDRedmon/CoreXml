using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Sdk;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;
using static SystemTextXml.Tests.RuleIndexMetadataAudit;

namespace SystemTextXml.Tests;

public sealed class RuleIndexMetadataContractTests
{
    [Fact, Trait("Category", "Corpus")]
    public void Registry_and_original_citations_do_not_invent_exact_rule_or_behavior_credit()
    {
        using var registry = ReadReport(Path.Combine(CorpusRepository.Root, "tools/XmlConformance/rules/registry.json"), 1048576);
        CheckRegistry(registry.RootElement);
        var changed = JsonNode.Parse(registry.RootElement.GetRawText())!;
        changed["Profiles"]![0]!["Rules"]![0]!["Anchor"] = "different";
        Assert.ThrowsAny<XunitException>(() => CheckRegistry(JsonSerializer.SerializeToElement(changed)));
        Assert.Equal(new[] { "4a", "10", "77", "78" }, References("2.3 [4a][10] [77, 78]"));
        Assert.Equal(new[] { "4a", "10" }, References("[4a,10][4a]"));
        foreach (string raw in new[] { "[4-8]", "[E2]", "[04]", "[[4]]", "[4", "[4,]", "[4 5]", "[4 ]", "[ 4]", "[4]\n]", "[]" }) Assert.Null(References(raw));
        Assert.Empty(References("B. 2.3")!);
        var attrs = new Dictionary<string, string>(StringComparer.Ordinal) { ["SECTIONS"] = "4.3.3 [84]", ["RECOMMENDATION"] = "XML1.0" };
        var before = JsonSerializer.SerializeToElement(attrs);
        var result = Citation(attrs, "XML10-ed5"); Expect(result, "Qualification", "historical-or-edition-unspecified"); Expect(result, "OriginalEditionNames", new Dictionary<string, string>(StringComparer.Ordinal) { ["84"] = "Letter" }); Expect(result, "ExactRuleKeys", Array.Empty<string>()); Equal(before, JsonSerializer.SerializeToElement(attrs));
        attrs["SECTIONS"] = "2.3 [4a]"; attrs["EDITION"] = "5"; Expect(Citation(attrs, "XML10-ed5"), "ExactRuleKeys", Array.Empty<string>());
        attrs["SECTIONS"] = "[4a][5]"; Expect(Citation(attrs, "XML10-ed5"), "Qualification", "historical-or-edition-unspecified");
        attrs["VERSION"] = "1.1"; Expect(Citation(attrs, "XML10-ed5"), "ExactRuleKeys", Array.Empty<string>()); Expect(Citation(attrs, "XML10-ed5"), "Qualification", "historical-or-other-recommendation");
        foreach (var (number, key) in new[] { (140, "4"), (141, "5") })
        {
            attrs = new(StringComparer.Ordinal) { ["NAMESPACE"] = "yes", ["RECOMMENDATION"] = "XML1.0-errata4e", ["TYPE"] = "invalid", ["ENTITIES"] = "none", ["ID"] = $"invalid-sa-{number}", ["URI"] = $"{number}.xml", ["SECTIONS"] = $"2.3 [{key}]", ["EDITION"] = "5", ["VERSION"] = "1.0" };
            result = Citation(attrs, "XML10-ed5"); Expect(result, "Qualification", "historical-or-other-recommendation"); Expect(result, "ExactRuleKeys", Array.Empty<string>());
        }
        foreach (var (profile, family) in new[] { ("XML10-ed5", "XML1.0"), ("NS10-ed3", "NS1.0") })
        foreach (string suffix in new[] { "-errata4e", "-other", "garbage", " " })
            Expect(Citation(new Dictionary<string, string>(StringComparer.Ordinal) { ["SECTIONS"] = "[4]", ["RECOMMENDATION"] = family + suffix, ["EDITION"] = "5" }, profile), "Qualification", "historical-or-other-recommendation");
        Expect(Citation(new Dictionary<string, string>(StringComparer.Ordinal), "XML10-ed5"), "Qualification", "unmapped");
        Expect(Citation(new Dictionary<string, string>(StringComparer.Ordinal) { ["SECTIONS"] = "[04]" }, "XML10-ed5"), "Qualification", "ambiguous");
    }

    [Fact, Trait("Category", "Corpus")]
    public void Evidence_summary_counts_cases_once_and_preserves_failure_order_without_reclassification()
    {
        var profile = JsonSerializer.SerializeToElement(new
        {
            Cases = new[] { ("original-fail", "fail", true), ("null-prehash-harness", "harness-error", false), ("hashed-harness", "harness-error", true), ("unrun", "not-run", false) }
                .Select(c => new { Id = c.Item1, Observation = new { Status = c.Item2 }, CuratedFixtureEvidence = c.Item3 ? new object[] { new { }, new { } } : [] }),
            Rules = new[] { new { Kind = "VC", Key = "z", CuratedFixtureIds = Array.Empty<string>() }, new { Kind = "WFC", Key = "a", CuratedFixtureIds = new[] { "original-fail" } }, new { Kind = "VC", Key = "a", CuratedFixtureIds = Array.Empty<string>() } }
        });
        string before = CanonicalHash(profile);
        var expected = JsonSerializer.SerializeToElement(new
        {
            StatusCounts = new[] { new { Status = "fail", WithCuratedFixtureEvidence = 1, WithoutCuratedFixtureEvidence = 0 }, new { Status = "harness-error", WithCuratedFixtureEvidence = 1, WithoutCuratedFixtureEvidence = 1 }, new { Status = "not-run", WithCuratedFixtureEvidence = 0, WithoutCuratedFixtureEvidence = 1 } },
            FailIds = new[] { "original-fail" }, HarnessErrorIds = new[] { "null-prehash-harness", "hashed-harness" }, RulesWithoutCuratedFixtureIds = new[] { new { Kind = "VC", Key = "a" }, new { Kind = "VC", Key = "z" } }
        });
        Equal(expected, EvidenceSummary(profile)); Assert.Equal(before, CanonicalHash(profile));
    }
}
