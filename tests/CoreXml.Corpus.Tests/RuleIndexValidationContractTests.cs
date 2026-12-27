using System.Text.Json;
using System.Text.Json.Nodes;
using XmlConformance;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using static CoreXml.Tests.RuleIndexMetadataAudit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// The former rule-index API synthetic observation fixtures over the genuine
// catalog and pinned member identities. These are metadata only, not XML runs.
internal static class RuleIndexValidationContractTests
{
    internal static void Check(JsonElement actual, JsonElement trackedRegistry, CanonicalCorpusAudit.Original[] originals, IReadOnlyDictionary<string, RuleIndexCuratedAudit.Pin> pins, MatrixArchiveVerification archive, JsonElement overlay, string directory)
    {
        string controls = Path.Combine(directory, "index-validation"); Directory.CreateDirectory(controls);
        var selected = new[] {
            (Id: "id04", Member: "xmlconf/sun/invalid/id04.xml", Hash: "dd0762f3dfc0be4c98368cdd5a5b3ad00b8bbfafe75ebd3238f9bdac9247527d", Status: "pass", Execution: "pass", Evaluation: Node(new { Outcome = "accepted-to-eof", ExceptionType = (string?)null, LineNumber = (int?)null, LinePosition = (int?)null, SourceUri = (string?)null })),
            (Id: "id05", Member: "xmlconf/sun/invalid/id05.xml", Hash: "64fd94120f0f5a1551a6f06ea2bcfdde543c2dcc35ef7383b04e93d5fc36165a", Status: "fail", Execution: "mismatch", Evaluation: Node(new { Outcome = "rejected", ExceptionType = "System.Xml.XmlException", LineNumber = 2, LinePosition = 3, SourceUri = (string?)null })),
            (Id: "rmt-e3e-13", Member: "xmlconf/eduni/errata-3e/E13.xml", Hash: "40470ff5f2281476ed4521e066d85122e9cc240f1fa916f97bd095644540fa14", Status: "policy-excluded", Execution: "policy-excluded", Evaluation: Node(new { Outcome = "policy-excluded", ExceptionType = "System.NotSupportedException", LineNumber = (int?)null, LinePosition = (int?)null, SourceUri = (string?)null })) };
        foreach (var item in selected) { var original = originals.Where(o => string.Equals(o.Id, item.Id, StringComparison.Ordinal)).ShouldHaveSingleItem(); original.InputMember.ShouldBe(item.Member); original.Attributes["TYPE"].ShouldBe("invalid"); Hash(RuleIndexOriginalCorpusTests.ReadMember(archive, item.Member)).ShouldBe(item.Hash); }
        var members = selected.Select(s => s.Member).Append("xmlconf/xmlconf.xml").Order(StringComparer.Ordinal).Select(member => { byte[] bytes = RuleIndexOriginalCorpusTests.ReadMember(archive, member); return new { Member = member, Bytes = bytes.Length, Sha256 = Hash(bytes) }; }).ToArray();
        var provenance = Node(new { ArchiveSha256 = CanonicalCorpusAudit.ArchiveHash, MatchesPinnedArchive = true, ExtractedCorpusVerified = false, SelectedSnapshotVerified = true,
            SelectedSnapshot = new { Verified = true, ArchiveMemberPrefix = "xmlconf/", OverlayControlExcluded = true, Files = members.Length, Bytes = members.Sum(m => m.Bytes), ArchiveMembers = 3697, ArchiveLimit = 67108864, MemberLimit = 100000, ExpandedLimit = 268435456, Members = members } });
        var rows = new JsonArray();
        foreach (var row in actual.GetProperty("Rows").EnumerateArray())
        {
            var profile = row.GetProperty("Profile"); bool xml = string.Equals(Get(profile, "Id"), "XML10-ed5", StringComparison.Ordinal);
            var cases = new JsonArray(originals.Select((o, i) =>
            {
                var test = Node(new { o.Id, o.Attributes, Ordinal = i + 1, Status = "not-run", ExecutionStatus = "not-run", CoverageStatus = "not-applicable", CoverageReason = "Synthetic report control only", Reason = "No parser execution", InputSha256 = (string?)null, OriginalCoverageStatus = (string?)null, OriginalCoverageReason = (string?)null, ProductionEvaluation = (string?)null });
                if (xml && selected.Any(s => string.Equals(s.Id, o.Id, StringComparison.Ordinal)))
                {
                    var item = selected.Single(s => string.Equals(s.Id, o.Id, StringComparison.Ordinal)); test["Status"] = item.Status; test["ExecutionStatus"] = item.Execution; test["CoverageStatus"] = "applicable"; test["Reason"] = "Invented schema observation; not empirical acceptance"; test["InputSha256"] = item.Hash; test["ProductionEvaluation"] = item.Evaluation.DeepClone();
                }
                return test;
            }).ToArray());
            rows.Add(new JsonObject { ["Profile"] = Parse(profile), ["Results"] = cases });
        }
        var registry = Node(new { Profiles = new[] { "XML10-ed5", "NS10-ed3" }.Select(target =>
        {
            var source = trackedRegistry.GetProperty("Profiles").EnumerateArray().Where(p => string.Equals(Get(p, "Id"), target, StringComparison.Ordinal)).ShouldHaveSingleItem();
            var rules = pins.Values.Where(p => string.Equals(p.Profile, target, StringComparison.Ordinal)).SelectMany(p => p.Links).Distinct().OrderBy(r => r.Kind, StringComparer.Ordinal).ThenBy(r => r.Key, StringComparer.Ordinal);
            return new { Id = target, RecommendationUri = source.GetProperty("RecommendationUri"), SourceSha256 = source.GetProperty("SourceSha256"), Rules = rules.Select(r => new { r.Kind, r.Key, Name = r.Key, Anchor = r.Key }) };
        }) });
        JsonNode Header(bool candidate, string? generation)
        {
            var h = ProductionTransportArchiveTests.Header(candidate, false, generation);
            if (generation is null) h["EngineIdentity"]!.AsObject().Remove("OwnedExceptionType");
            h["ManifestSha256"] = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52"; h["AppliedOverlay"] = Parse(overlay); h["Provenance"] = provenance.DeepClone();
            h["BehaviorSelection"] = "all-applicable"; h["SelectedCases"] = new JsonArray(); h["Executions"] = 3; h["ReservedWork"] = 50331648; h["SnapshotBytes"] = members.Sum(m => m.Bytes);
            h["Baseline"] = candidate ? Node(new { ExpectedCases = 2585, ActualCases = 2585, CountMatches = true, IdentityVerified = false, HistoricalIdentity = (string?)null, TransitionLedger = (string?)null }) : Node(new { IdentityVerified = true, HistoricalIdentity = new { IdentityVerified = true, OrderedIdsVerified = true, EffectiveTestAttributesVerified = true } });
            h["Rows"] = rows.DeepClone();
            if (candidate && generation is not null) Case(h, "id05")["ProductionEvaluation"]!["ExceptionType"] = "CoreXml.XmlProcessingException";
            return h;
        }
        JsonNode Case(JsonNode h, string id) => h["Rows"]![4]!["Results"]!.AsArray().Single(c => string.Equals((string)c!["Id"]!, id, StringComparison.Ordinal))!;
        var baseline = Header(true, null); var reg = Element(registry); string registryHash = Save("synthetic-registry.json", registry);
        var initial = Build(Element(baseline), reg, originals, pins, archive, overlay);
        Expect(initial, "ProductionStructuredOutcomes", true); Equal(initial.GetProperty("Baseline"), Element(baseline["Baseline"]!));
        var bound = initial.GetProperty("ArchiveBinding"); Equal(bound.GetProperty("SelectedSnapshot"), Element(provenance["SelectedSnapshot"]!));
        bound.GetProperty("Profiles")[0].GetProperty("Bindings").EnumerateArray().Select(b => Get(b, "Id")).Order(StringComparer.Ordinal).ShouldBe(new[] { "rmt-e3e-13", "id04", "id05" }.Order(StringComparer.Ordinal));
        bound.GetProperty("Profiles")[1].GetProperty("Bindings").EnumerateArray().ShouldBeEmpty();
        foreach (var s in selected)
        {
            var c = initial.GetProperty("Profiles")[0].GetProperty("Cases").EnumerateArray().Where(c => string.Equals(Get(c, "Id"), s.Id, StringComparison.Ordinal)).ShouldHaveSingleItem(); Expect(c.GetProperty("Observation"), "Status", s.Status); Equal(Element(s.Evaluation), c.GetProperty("ProductionEvaluation"));
        }
        var withFourth = registry.DeepClone(); withFourth["Profiles"]!.AsArray().Add(Parse(trackedRegistry.GetProperty("Profiles")[2])); Equal(initial, Build(Element(baseline), Element(withFourth), originals, pins, archive, overlay));
        // All supported routing generations and the legacy assertion-only API.
        foreach (bool candidate in new[] { true, false })
        foreach (string? generation in new string?[] { null, "historical-native-reader-source-v1", "consolidated-core-reader-source-v2" })
        {
            var header = Header(candidate, generation); string lane = (candidate ? "candidate-" : "legacy-") + (generation is null ? "unmarked" : generation.EndsWith("v1", StringComparison.Ordinal) ? "v1" : "v2");
            string sha = Save(lane + "-input.json", header); var value = Element(header); string before = CanonicalHash(value);
            var index = Build(value, reg, originals, pins, candidate ? archive : null, overlay); CanonicalHash(value).ShouldBe(before);
            index.TryGetProperty("ArchiveBinding", out _).ShouldBe(candidate); index.TryGetProperty("RoutingContract", out _).ShouldBe(generation is not null); Equal(value.GetProperty("EngineIdentity"), index.GetProperty("EngineIdentity"));
            WriteIndex(Path.Combine(controls, lane + "-api.json"), index, sha, registryHash, false);
        }

        string rejected = Path.Combine(controls, "refused.json"); var refusalLabels = new List<string>();
        void Refuse(string label, Action<JsonNode> mutate, JsonNode? source = null, JsonNode? changedRegistry = null, bool withArchive = true)
        {
            var changed = (source ?? baseline).DeepClone(); mutate(changed); var value = Element(changed);
            var error = TestRecord.Exception(() => BuildAndWrite(rejected, value, new string('0', 64), changedRegistry is null ? reg : Element(changedRegistry), registryHash, originals, pins, withArchive ? archive : null, overlay));
            (error is ShouldAssertException or InvalidOperationException or KeyNotFoundException or FormatException).ShouldBeTrue(label + ": " + (error?.ToString() ?? "accepted")); File.Exists(rejected).ShouldBeFalse(); refusalLabels.Add(label);
        }
        Refuse("requires-archive", _ => { }, withArchive: false);
        foreach (var (name, mutate) in new (string, Action<JsonNode>)[]
        {
            ("archive-count-float", h => h["Provenance"]!["SelectedSnapshot"]!["ArchiveMembers"] = JsonNode.Parse("3697.0")),
            ("files-float", h => h["Provenance"]!["SelectedSnapshot"]!["Files"] = JsonNode.Parse("4.0")),
            ("bytes-float", h => h["Provenance"]!["SelectedSnapshot"]!["Bytes"] = JsonNode.Parse(members.Sum(m => m.Bytes) + ".0")),
            ("snapshot-hash", h => h["Provenance"]!["SelectedSnapshot"]!["Members"]![0]!["Sha256"] = new string('0', 64)),
            ("validation", h => h["ProcessingAxes"]!["Validation"] = "validating"), ("axis-transport", h => h["ProcessingAxes"]!["Transport"] = "original-byte-stream-bom-and-declaration"),
            ("policy", h => h["ProductionPolicy"]!["ExternalResolution"] = "allowed"), ("role", h => h["EngineIdentity"]!["Components"]![0]!["Role"] = "production-secure-wrapper"),
            ("execution-limit", h => h["ExecutionLimit"] = 3), ("native-transport", h => h["Transport"] = "Stream"), ("capped-transport", h => h["Transport"] = "Public candidate original-byte nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16"),
            ("decoded-public", h => h["ProductionDecodedPolicy"] = new JsonObject()), ("decoded", h => h["DecodedPolicy"] = new JsonObject()), ("selected", h => h["BehaviorSelection"] = "selected-ids"), ("baseline", h => h["Baseline"]!["IdentityVerified"] = true),
            ("uri", h => Case(h, "id05")["Attributes"]!["URI"] = "changed-original.xml"), ("type", h => Case(h, "id05")["Attributes"]!["TYPE"] = "not-wf"),
            ("ordinal", h => Case(h, "id05")["Ordinal"] = (int)Case(h, "id05")["Ordinal"]! + 1), ("hash", h => Case(h, "id05")["InputSha256"] = new string('0', 64)), ("hash-null", h => Case(h, "id05")["InputSha256"] = null),
            ("outcome", h => Case(h, "id05")["ProductionEvaluation"]!["Outcome"] = "unknown"), ("status", h => { Case(h, "id05")["Status"] = "pass"; Case(h, "id05")["ExecutionStatus"] = "pass"; }),
            ("eof", h => Case(h, "id05")["ProductionEvaluation"] = selected[0].Evaluation.DeepClone()), ("extra-evidence", h => Case(h, "id05")["ProductionEvaluation"]!["InputSha256"] = selected[1].Hash),
            ("exception", h => Case(h, "id05")["ProductionEvaluation"]!["ExceptionType"] = "System.NotSupportedException"), ("bool-coordinate", h => Case(h, "id05")["ProductionEvaluation"]!["LineNumber"] = true),
            ("partial-coordinate", h => Case(h, "id05")["ProductionEvaluation"]!["LinePosition"] = null), ("uri-number", h => Case(h, "id05")["ProductionEvaluation"]!["SourceUri"] = 42), ("opt-in", h => h["ProductionStructuredOutcomes"] = false),
            ("indeterminate", h => { Case(h, "id05")["Status"] = "unverified"; Case(h, "id05")["ExecutionStatus"] = "indeterminate"; }),
            ("no-executions", h => { foreach (var s in selected) { var c = Case(h, s.Id); c["InputSha256"] = null; c["Status"] = "not-run"; c["ExecutionStatus"] = "not-run"; c["ProductionEvaluation"] = null; } h["Executions"] = 0; h["ReservedWork"] = 0; })
        }) Refuse(name, mutate);
        var marked = Header(true, "consolidated-core-reader-source-v2");
        foreach (var (legacy, backend) in new (bool, string?)[] { (false, null), (true, "owned-core-reader"), (true, null), (false, "nonshipping-historical-native-reader") })
            Refuse($"marked-policy-{legacy}-{backend}", h => { var p = h["ProductionPolicy"]!.AsObject(); p.Remove("ReaderBackend"); if (legacy) p["UseNativeReader"] = false; if (backend is not null) p["ReaderBackend"] = backend; }, marked);
        Refuse("marked-role", h => h["EngineIdentity"]!["Components"]![0]!["Role"] = "production-public-event-reader", marked); Refuse("marked-name", h => h["EngineIdentity"]!["Components"]![0]!["Name"] = "production-public-candidate-reader", marked);
        Refuse("marked-engine", h => h["EngineIdentity"]!["Engine"] = "native", marked); Refuse("missing-marker", h => h.AsObject().Remove("RoutingContract"), marked); Refuse("marked-exception-swap", h => Case(h, "id05")["ProductionEvaluation"]!["ExceptionType"] = "System.Xml.XmlException", marked);
        var legacyMarked = Header(false, "consolidated-core-reader-source-v2");
        Refuse("legacy-owned-route", h => h["EngineIdentity"] = marked["EngineIdentity"]!.DeepClone(), legacyMarked, withArchive: false);
        Refuse("legacy-event-route", h => { var identity = marked["EngineIdentity"]!.DeepClone(); identity["Components"]![0]!["Role"] = "production-public-event-reader"; h["EngineIdentity"] = identity; }, legacyMarked, withArchive: false);
        Refuse("legacy-marker", h => { h.AsObject().Remove("RoutingContract"); h.AsObject().Remove("EngineLabelSemantics"); }, legacyMarked, withArchive: false);
        Refuse("legacy-guard", h => h["EngineIdentity"]!["Components"]![0]!["Sha256"] = new string('c', 64), legacyMarked, withArchive: false);
        foreach (var (label, mutate) in new (string, Action<JsonNode>)[] {
            ("duplicate-rule", r => r["Profiles"]![0]!["Rules"]!.AsArray().Add(r["Profiles"]![0]!["Rules"]![0]!.DeepClone())), ("missing-rule", r => r["Profiles"]![0]!["Rules"]!.AsArray().RemoveAt(0)),
            ("duplicate-profile", r => r["Profiles"]!.AsArray().Add(r["Profiles"]![0]!.DeepClone())), ("missing-profile", r => r["Profiles"]!.AsArray().RemoveAt(1)), ("source-hash", r => r["Profiles"]![0]!["SourceSha256"] = new string('0', 64)),
            ("wrong-anchor", r => r["Profiles"]![0]!["Rules"]![0]!["Anchor"] = "wrong"), ("wrong-kind", r => r["Profiles"]![0]!["Rules"]![0]!["Kind"] = "wrong"), ("long-name", r => r["Profiles"]![0]!["Rules"]![0]!["Name"] = new string('a', 513)) })
        { var changed = registry.DeepClone(); mutate(changed); Refuse(label, _ => { }, changedRegistry: changed); }

        // Direct old status/family controls also cover the legacy assertion-only
        // lane where the registry fingerprint is independent of status metadata.
        foreach (var (status, sha, exec, coverage, family, accepted) in new (string, string?, string, string, string, bool)[]
        {
            ("applicable", null, "not-run", "applicable", "XML1.0", true), ("not-evaluated", null, "not-run", "applicable", "XML1.0", true),
            ("pass", null, "not-run", "applicable", "XML1.0", false), ("fail", null, "not-run", "applicable", "XML1.0", false),
            ("applicable", selected[0].Hash, "pass", "applicable", "XML1.0", false), ("not-evaluated", selected[0].Hash, "indeterminate", "applicable", "XML1.0", false),
            ("pass", selected[0].Hash, "pass", "not-applicable", "XML1.0", false), ("pass", selected[0].Hash, "pass", "applicable", "NS1.0", false),
            ("not-evaluated", null, "not-run", "applicable", "NS1.0", false), ("harness-error", null, "not-run", "applicable", "XML1.0", true), ("harness-error", selected[0].Hash, "indeterminate", "applicable", "XML1.0", true)
        })
        {
            var test = JsonSerializer.SerializeToElement(new { Status = status, InputSha256 = sha, ExecutionStatus = exec, CoverageStatus = coverage, Attributes = new { RECOMMENDATION = family } });
            if (accepted) ProductionTransportAudit.CheckStatus(test, "XML10-ed5"); else Should.Throw<ShouldAssertException>(() => ProductionTransportAudit.CheckStatus(test, "XML10-ed5"));
            // Re-exercise the full index on the unchanged actual inventory;
            // family-only controls above isolate the rule from catalog drift.
            if (!string.Equals(family, "XML1.0", StringComparison.Ordinal)) continue;
            void Change(JsonNode h) { var c = Case(h, "id04"); c["Status"] = status; c["InputSha256"] = sha; c["ExecutionStatus"] = exec; c["CoverageStatus"] = coverage; }
            string label = "legacy-status-" + status + "-" + (sha is null ? "null" : "hash") + "-" + coverage;
            if (!accepted) { Refuse(label, Change, Header(false, null), withArchive: false); continue; }
            var legacy = Header(false, null); Change(legacy); string hash = Save(label + "-input.json", legacy);
            var report = Build(Element(legacy), reg, originals, pins, null, overlay);
            var indexed = report.GetProperty("Profiles")[0].GetProperty("Cases").EnumerateArray().Where(c => string.Equals(Get(c, "Id"), "id04", StringComparison.Ordinal)).ShouldHaveSingleItem(); Expect(indexed.GetProperty("Observation"), "InputSha256", sha); Expect(indexed.GetProperty("Observation"), "Status", status);
            WriteIndex(Path.Combine(controls, label + "-api.json"), report, hash, registryHash, false);
        }
        Should.Throw<ShouldAssertException>(() => BuildAndWrite(rejected, Element(Header(false, null)), new string('0', 64), reg, registryHash, originals, pins, null, overlay, fixtureOutputs: true)); File.Exists(rejected).ShouldBeFalse();
        string existing = Path.Combine(controls, "existing.json"); byte[] sentinel = [7, 8, 9]; File.WriteAllBytes(existing, sentinel);
        ShouldlyTestExtensions.ShouldThrowExact<IOException>(() => WriteIndex(existing, initial, new string('0', 64), registryHash, false)); File.ReadAllBytes(existing).ShouldBe(sentinel);
        Save("refusal-controls.json", Node(new { Refusals = refusalLabels, DirectStatusControls = 11, FixtureOutputArchiveRequired = true, ExistingOutputUnchanged = true, Scope = "Synthetic metadata only, no parser evidence." }));
        string Save(string name, JsonNode value) { byte[] raw = JsonSerializer.SerializeToUtf8Bytes(value); using var f = new FileStream(Path.Combine(controls, name), FileMode.CreateNew); f.Write(raw); return Hash(raw); }
    }

    private static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value)!;
    private static JsonNode Parse(JsonElement value) => JsonNode.Parse(value.GetRawText())!;
    private static JsonElement Element(JsonNode value) => JsonSerializer.SerializeToElement(value);
}
