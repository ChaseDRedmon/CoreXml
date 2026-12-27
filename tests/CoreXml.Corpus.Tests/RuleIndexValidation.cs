using System.Text.Json;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// The index validates supplied observations, not transport agreement or a
// complete execution. Unlike the comparison audit it admits partial supplied
// observations under all-applicable selection and does not validate summaries.
internal static class RuleIndexValidation
{
    internal static void CheckCandidate(JsonElement report, CanonicalCorpusAudit.Original[] originals)
    {
        (report.TryGetProperty("ProductionStructuredOutcomes", out var optIn) && optIn.ValueKind == JsonValueKind.True).ShouldBeTrue("candidate requires opted-in structured outcomes");
        string type = ProductionTransportAudit.CheckPolicy(report, false, true, live: false, index: true) ?? "System.Xml.XmlException";
        Expect(report, "ManifestSha256", "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52");
        var baseline = report.GetProperty("Baseline"); Expect(baseline, "ExpectedCases", 2585); Expect(baseline, "ActualCases", 2585); Expect(baseline, "CountMatches", true); Expect(baseline, "IdentityVerified", false); Null(baseline, "HistoricalIdentity", "TransitionLedger");
        var provenance = report.GetProperty("Provenance"); Expect(provenance, "ArchiveSha256", CanonicalCorpusAudit.ArchiveHash); Expect(provenance, "MatchesPinnedArchive", true); Expect(provenance, "SelectedSnapshotVerified", true); Expect(provenance, "ExtractedCorpusVerified", false);
        var snapshot = provenance.GetProperty("SelectedSnapshot"); Expect(snapshot, "Verified", true); Expect(snapshot, "ArchiveMemberPrefix", "xmlconf/"); Expect(snapshot, "OverlayControlExcluded", true); Expect(snapshot, "ArchiveLimit", 67108864); Expect(snapshot, "MemberLimit", 100000); Expect(snapshot, "ExpandedLimit", 268435456);
        var members = snapshot.GetProperty("Members").EnumerateArray().ToArray(); members.Length.ShouldBeInRange(1,10000);
        foreach (var member in members)
        {
            string name = Get(member, "Member"); name.ShouldStartWith("xmlconf/",Shouldly.Case.Sensitive); name.ShouldNotContain('\\'); name.Split('/').ShouldAllMatch(part => (part is not ("" or "." or "..")).ShouldBeTrue());
            member.GetProperty("Bytes").GetInt32().ShouldBeInRange(0,4194304); Get(member, "Sha256").ShouldMatch("^[0-9a-f]{64}$");
        }
        string[] names = members.Select(m => Get(m, "Member")).ToArray(); (names).ToArray().ShouldBe((names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)).ToArray());
        Expect(snapshot, "Files", members.Length); Expect(snapshot, "Bytes", members.Sum(m => (long)m.GetProperty("Bytes").GetInt32()));
        report.GetProperty("SnapshotBytes").GetInt64().ShouldBeInRange(snapshot.GetProperty("Bytes").GetInt64(),67108864);
        Expect(report, "BehaviorSelection", "all-applicable"); report.GetProperty("SelectedCases").EnumerateArray().ShouldBeEmpty();
        var rows = report.GetProperty("Rows").EnumerateArray().ToArray(); (rows.Select(r => Get(r.GetProperty("Profile"), "Id"))).ToArray().ShouldBe((Profiles).ToArray()); originals.Length.ShouldBe(2585);
        var cached = new Dictionary<int, JsonElement>();
        for (int p = 0; p < rows.Length; p++)
        {
            string target = Profiles[p]; bool supported = target is "XML10-ed5" or "NS10-ed3";
            ProductionTransportAudit.CheckProfile(rows[p].GetProperty("Profile"), target, Recommendations[p]);
            var cases = rows[p].GetProperty("Results").EnumerateArray().ToArray(); cases.Length.ShouldBe(originals.Length);
            for (int i = 0; i < cases.Length; i++)
            {
                var test = cases[i]; Expect(test, "Ordinal", i + 1); Expect(test, "Id", originals[i].Id); Expect(test, "Attributes", originals[i].Attributes); Null(test, "OriginalCoverageStatus", "OriginalCoverageReason");
                ProductionTransportAudit.CheckCaseStatus(test, target); ProductionTransportAudit.ValidateEvaluation(test, type);
                if (test.GetProperty("InputSha256").ValueKind != JsonValueKind.Null)
                {
                    supported.ShouldBeTrue("candidate execution outside supported profile");
                    var observation = JsonSerializer.SerializeToElement(new[] { test.GetProperty("InputSha256"), test.GetProperty("Status"), test.GetProperty("Reason"), test.GetProperty("ProductionEvaluation") });
                    if (!cached.TryAdd(i + 1, observation)) Equal(cached[i + 1], observation);
                }
            }
        }
        cached.ShouldNotBeEmpty(); Expect(report, "Executions", cached.Count); Expect(report, "ReservedWork", (long)cached.Count * 16777216);
    }

    internal static JsonElement[] CheckRegistry(JsonElement registry)
    {
        var profiles = registry.GetProperty("Profiles").EnumerateArray().ToArray(); profiles.Length.ShouldBeInRange(1,32); profiles.Select(p => Get(p, "Id")).Distinct(StringComparer.Ordinal).Count().ShouldBe(profiles.Length);
        return new[] { ("XML10-ed5", "https://www.w3.org/TR/2008/REC-xml-20081126/", "f58a4b9e1e5b8bac13fb55c4e5c7c8c5e2c176aa45ee68e2f1ab2498511927ec"), ("NS10-ed3", "https://www.w3.org/TR/2009/REC-xml-names-20091208/", "b4a649e5fdab9852d68eca21442481599164949bcdee5549f2ec7e38fb3cd3a8") }.Select(target =>
        {
            var profile = profiles.Where(p => string.Equals(Get(p, "Id"), target.Item1, StringComparison.Ordinal)).ShouldHaveSingleItem(); Expect(profile, "RecommendationUri", target.Item2); string.Equals(Get(profile, "SourceSha256"), target.Item3, StringComparison.Ordinal).ShouldBeTrue("named constraint recommendation hash mismatch");
            var rules = profile.GetProperty("Rules").EnumerateArray().ToArray(); rules.Length.ShouldBeInRange(1,2000); var seen = new HashSet<(string, string)>();
            foreach (var rule in rules)
            {
                string kind = Get(rule, "Kind"), key = Get(rule, "Key"); (new[] { "production", "WFC", "VC", "NSC" }).Contains(kind, StringComparer.Ordinal).ShouldBeTrue();
                foreach (string field in new[] { "Key", "Name", "Anchor" }) Get(rule, field).Length.ShouldBeInRange(1,512);
                seen.Add((kind, key)).ShouldBeTrue("duplicate rule");
                if (string.Equals(kind, "production", StringComparison.Ordinal)) key.ShouldMatch(@"\A[1-9][0-9]*[a-z]?\z"); else Expect(rule, "Anchor", key);
            }
            return profile;
        }).ToArray();
    }
}
