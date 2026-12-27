using System.Text.Json;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Historical report projection only. No parser invocation or current runtime credit.
internal static class SealedValidityAudit
{
    internal const string Revision = "453d668a43e9bfb4a02110a83d2447814c0f5a92";
    internal const string ReportHash = "19b081f48357547f493216f3358d40a98517bdd25af4b1aa68a8161bb49298df";
    internal const string ReceiptHash = "5874d6be0f9501a26f66cffc8522d4d8a6ea3462e1b57e184c13b58e6002f5eb";
    internal const string ArtifactHash = "dc559255b103eae35013bb5c23ca9cd34b95d7845ac37bb2110a87877a47b2b6";
    private static readonly (string Edition, string Id, string Hash)[] Profiles =
    [
        ("Fourth", "XML10-ed4", "1c417145ea53b1e9016c35a601309d7757083c3df29cfd2436fe110cdeb32ace"),
        ("Fifth", "XML10-ed5", "2f155711b3a5bd3a06bbc5350740ec852f8bd71c5ae8bbc7ddd99c1735da0a77")
    ];
    // Literal first diagnostics, independently attributed; shared links overlap.
    private static readonly Dictionary<string, (string Rule, int Count)> Direct = new(StringComparer.Ordinal)
    {
        ["vc-roottype"] = ("RootElementType", 8), ["vc-check-rmd"] = ("StandaloneDocumentDeclaration", 24),
        ["elementvalid"] = ("ElementValid", 40), ["ValueType"] = ("AttributeValueType", 28),
        ["EDUnique"] = ("UniqueElementTypeDeclaration", 4), ["vc-MixedChildrenUnique"] = ("NoDuplicateTypes", 4),
        ["id"] = ("ID", 4), ["one-id-per-el"] = ("OneIDperElementType", 4), ["id-default"] = ("IDAttributeDefault", 4),
        ["idref"] = ("IDREF", 12), ["entname"] = ("EntityName", 20), ["notatn"] = ("NotationAttributes", 8),
        ["OneNotationPer"] = ("OneNotationPerElementType", 4), ["NoNotationEmpty"] = ("NoNotationonEmptyElement", 4),
        ["NoDuplicateTokens"] = ("NoDuplicateTokens", 4), ["enum"] = ("Enumeration", 4), ["RequiredAttr"] = ("RequiredAttribute", 4),
        ["FixedAttr"] = ("FixedAttributeDefault", 8), ["not-declared"] = ("NotationDeclared", 16), ["UniqueNotationName"] = ("UniqueNotationName", 4)
    };
    private static readonly Dictionary<string, string[]> Shared = new(StringComparer.Ordinal)
    {
        ["id"] = ["attribute.id.lexical"], ["nmtok"] = ["attribute.nmtoken.invalid", "attribute.nmtokens.empty"],
        ["defattrvalid"] = ["unused.entity.lexical-invalid", "unused.idref.lexical-invalid", "unused.nmtoken.invalid"]
    };
    private static readonly Dictionary<string, string> Other = new(StringComparer.Ordinal)
    {
        ["vc-PEinMarkupDecl"] = "bounded-structural-positive", ["vc-PEinGroup"] = "structural-prior-decision-no-package-row",
        ["condsec-nesting"] = "excluded-conditional-sections", ["vc-entdeclared"] = "separate-E13-incomplete-invalid-no-package-row"
    };
    private static readonly Dictionary<string, int> Totals = new(StringComparer.Ordinal) { ["Valid"] = 264, ["Invalid"] = 212, ["Incomplete"] = 12, ["XmlProcessingException"] = 4 };

    internal static JsonDocument Pinned(byte[] bytes, string hash)
    {
        string.Equals(hash, Hash(bytes), StringComparison.Ordinal).ShouldBeTrue("Unexpected digest; expected " + hash); // authenticate before JSON decoding
        return JsonDocument.Parse(bytes);
    }

    internal static JsonElement Project(JsonElement report, JsonElement receipt, JsonElement registry)
    {
        foreach (var source in new[] { report, receipt })
        {
            Expect(source, "qualifiedRevision", Revision); Expect(source, "fixtureCount", 123); Expect(source, "observationCount", 984);
            Expect(source, "completeNormativeMatches", 952); Expect(source, "nonNormativeMatches", 32);
        }
        Expect(report, "schema", "stx-finite-dual-edition-internal-dtd-v1"); Expect(report, "mismatches", 0); Expect(report, "contractMatched", true);
        var observations = report.GetProperty("observations").EnumerateArray().ToArray(); observations.Length.ShouldBe(984);
        var axes = new HashSet<(string Edition, string Transport, int? Cap)>(from profile in Profiles from transport in new[] { "TextReader", "UTF8Stream" } from cap in new int?[] { null, 1 } select (profile.Edition, transport, cap));
        var coverage = new Dictionary<string, HashSet<(string, string, int?)>>(StringComparer.Ordinal);
        var rows = new List<JsonElement>();
        for (int index = 0; index < observations.Length; index++)
        {
            var row = observations[index]; string fixture = Get(row, "fixtureId"), edition = Get(row, "edition"), transport = Get(row, "transport");
            var readCap = row.GetProperty("readCap"); int? cap = readCap.ValueKind == JsonValueKind.Null ? null : readCap.GetInt32();
            var axis = (edition, transport, cap); axes.ShouldContain(axis);
            if (!coverage.TryGetValue(fixture, out var seen)) coverage.Add(fixture, seen = []);
            seen.Add(axis).ShouldBeTrue("Duplicate fixture axis");
            var expected = row.GetProperty("expected"); var actual = row.GetProperty("actual"); var exception = row.GetProperty("exception");
            string outcome = Get(expected, "Outcome"); bool complete = outcome is "Valid" or "Invalid";
            Expect(row, "matched", true); row.GetProperty("differences").EnumerateArray().ShouldBeEmpty();
            Expect(row, "classification", complete ? "FiniteCompleteLiteralMatch" : "ContractOnly_NotNormativePass");
            object observed;
            if (string.Equals(outcome, "XmlProcessingException", StringComparison.Ordinal))
            {
                Null(row, "actual"); Expect(exception, "type", "System.Text.Xml.XmlProcessingException"); Null(expected, "Rule", "ReachedEndOfFile", "IsComplete");
                observed = new { Outcome = outcome, ExceptionType = Get(exception, "type"), Line = exception.GetProperty("line"), Column = exception.GetProperty("column") };
            }
            else
            {
                Totals.Keys.Contains(outcome, StringComparer.Ordinal).ShouldBeTrue(); Null(row, "exception"); Expect(actual, "Validity", outcome); Expect(actual, "ReachedEndOfFile", true); Expect(actual, "IsComplete", complete);
                foreach (string key in new[] { "ReachedEndOfFile", "IsComplete", "DocumentTypeName", "Standalone", "Rule" }) Equal(expected.GetProperty(key), actual.GetProperty(key));
                foreach (var (key, field) in new[] { ("Line", "LineNumber"), ("Column", "LinePosition") })
                    if (expected.GetProperty(key).ValueKind != JsonValueKind.Null) Equal(expected.GetProperty(key), actual.GetProperty(field));
                if (string.Equals(outcome, "Invalid", StringComparison.Ordinal))
                {
                    actual.GetProperty("Rule").ValueKind.ShouldBe(JsonValueKind.String);
                    (actual.GetProperty("LineNumber").GetInt32() > 0 && actual.GetProperty("LinePosition").GetInt32() > 0).ShouldBeTrue();
                }
                else Null(actual, "Rule");
                observed = new { Outcome = Get(actual, "Validity"), ReachedEndOfFile = actual.GetProperty("ReachedEndOfFile"), IsComplete = actual.GetProperty("IsComplete"),
                    Rule = actual.GetProperty("Rule"), Line = actual.GetProperty("LineNumber"), Column = actual.GetProperty("LinePosition") };
            }
            rows.Add(JsonSerializer.SerializeToElement(new { Row = index, Fixture = fixture, Edition = edition, Transport = transport, ReadCap = cap,
                Expected = new[] { "Outcome", "ReachedEndOfFile", "IsComplete", "Rule", "Line", "Column" }.ToDictionary(k => k, expected.GetProperty, StringComparer.Ordinal),
                Actual = observed, Classification = Get(row, "classification"), Citations = row.GetProperty("citations") }));
        }
        coverage.Count.ShouldBe(123); coverage.Values.ShouldAllMatch(a => a.SetEquals(axes).ShouldBeTrue());
        var profiles = new List<object>();
        foreach (var (edition, id, hash) in Profiles)
        {
            var profile = registry.GetProperty("Profiles").EnumerateArray().Where(p => string.Equals(Get(p, "Id"), id, StringComparison.Ordinal)).ShouldHaveSingleItem();
            CanonicalHash(profile).ShouldBe(hash);
            var subset = rows.Where(r => string.Equals(Get(r, "Edition"), edition, StringComparison.Ordinal)).ToArray(); var actual = subset.Select(r => r.GetProperty("Actual")).ToArray();
            Equal(JsonSerializer.SerializeToElement(Totals), JsonSerializer.SerializeToElement(actual.GroupBy(r => Get(r, "Outcome"), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal)));
            string uri = Get(profile, "RecommendationUri").TrimEnd('/');
            IEnumerable<string> Citations(JsonElement r) => r.GetProperty("Citations").EnumerateArray().Select(c => c.GetString()!);
            subset.SelectMany(Citations).ShouldAllMatch(c => c.Split('#')[0].TrimEnd('/').ShouldBe(uri));
            string FirstRule(JsonElement r) => Get(r.GetProperty("Actual"), "Rule");
            var invalid = subset.Where(r => string.Equals(Get(r.GetProperty("Actual"), "Outcome"), "Invalid", StringComparison.Ordinal)).ToArray();
            var counts = Direct.Values.ToDictionary(p => p.Rule, p => p.Count, StringComparer.Ordinal); counts.Add("DeterministicContentModel", 4);
            Equal(JsonSerializer.SerializeToElement(counts), JsonSerializer.SerializeToElement(invalid.GroupBy(FirstRule, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal)));
            var rules = new List<Dictionary<string, object?>>();
            foreach (var rule in profile.GetProperty("Rules").EnumerateArray().Where(r => string.Equals(Get(r, "Kind"), "VC", StringComparison.Ordinal)))
            {
                string key = Get(rule, "Key"); bool direct = Direct.TryGetValue(key, out var first); string[] shared = Shared.GetValueOrDefault(key, []);
                var selected = invalid.Where(r => (direct && string.Equals(FirstRule(r), first.Rule, StringComparison.Ordinal)) || (string.Equals(FirstRule(r), "AttributeValueType", StringComparison.Ordinal) && shared.Contains(Get(r, "Fixture")))).ToArray();
                if (Other.TryGetValue(key, out string? disposition))
                {
                    if (string.Equals(key, "vc-PEinMarkupDecl", StringComparison.Ordinal))
                    {
                        selected = subset.Where(r => string.Equals(Get(r, "Fixture"), "pe.one-level.no", StringComparison.Ordinal) && string.Equals(Get(r.GetProperty("Actual"), "Outcome"), "Valid", StringComparison.Ordinal)).ToArray(); selected.Length.ShouldBe(4);
                    }
                }
                else
                {
                    disposition = "representative-complete-invalid"; selected.Length.ShouldBe((direct ? first.Count : 0) + 4 * shared.Length);
                }
                selected.ShouldAllMatch(r => Citations(r).Any(c => c.EndsWith("#" + key, StringComparison.Ordinal)).ShouldBeTrue());
                var metadata = rule.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal);
                metadata.Add("Disposition", disposition); metadata.Add("Rows", selected.Select(r => r.GetProperty("Row").GetInt32()).ToArray()); rules.Add(metadata);
            }
            rules.Count.ShouldBe(26);
            rules.Select(r => ((JsonElement)r["Key"]!).GetString()).Order(StringComparer.Ordinal).ShouldBe(Direct.Keys.Concat(Shared.Keys).Concat(Other.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
            profiles.Add(new { Id = id, RecommendationUri = Get(profile, "RecommendationUri"), SourceSha256 = Get(profile, "SourceSha256"), Counts = Totals, Rules = rules,
                Determinism = new { Anchor = "sec-element-content", Rows = invalid.Where(r => string.Equals(FirstRule(r), "DeterministicContentModel", StringComparison.Ordinal)).Select(r => r.GetProperty("Row").GetInt32()).ToArray() } });
        }
        return JsonSerializer.SerializeToElement(new { Schema = "stx-sealed-validity-index-v1", QualifiedRevision = Revision, ReportSha256 = ReportHash, ReceiptSha256 = ReceiptHash,
            PriorDecisionSha256 = new { ProcessorClosure = "1a308b22a06edc4158356278382f4189d1794703b9edcc455f78b5eb8f3ad942", PENesting = "c3d1f5b5b7c624f73e47349e01953f7f9bca894089ad8d178aa5d2491ca8eaa2",
                E13ProcessorObligations = "e7157cb1ad7f51b1b7c83c43292deded462af5a37321bc22614070072b9421c2" },
            Scope = "Historical finite literal matches; no unrestricted validity or current runtime qualification. Row offsets are zero-based. Shared rule links overlap. TextReader is decoded input, not byte evidence.",
            Profiles = profiles, Observations = rows });
    }
}
