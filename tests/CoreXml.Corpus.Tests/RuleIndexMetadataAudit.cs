using System.Text.Json;
using System.Text.RegularExpressions;
using XmlConformance;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Complete finite index projection of retained actual ordinary reports, not a
// normative verdict or authentication of historical execution. Legacy unbound
// output preserves input assertions rather than claiming archive binding.
internal static class RuleIndexMetadataAudit
{
    private static readonly string[] HistoricalNames = ["Letter", "BaseChar", "Ideographic", "CombiningChar", "Digit", "Extender"];
    internal static string[]? References(string raw)
    {
        const string group = @"\[(?<ref>[^\[\]]*)\]";
        // Python's Unicode whitespace includes these four separators as well.
        const string space = @"[\s\x1c-\x1f]";
        var groups = Regex.Matches(raw, group, RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1));
        string remainder = Regex.Replace(raw, group, "", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1));
        if (remainder.Contains('[') || remainder.Contains(']') || groups.Any(g => !Regex.IsMatch(g.Groups["ref"].Value, $@"\A[1-9][0-9]*[a-z]?(?:{space}*,{space}*[1-9][0-9]*[a-z]?)*\z", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1)))) return null;
        return groups.SelectMany(g => g.Groups["ref"].Value.Split(',')).Select(k => Regex.Replace(k, $@"\A{space}+|{space}+\z", "", RegexOptions.ExplicitCapture, TimeSpan.FromSeconds(1))).Distinct(StringComparer.Ordinal).ToArray();
    }

    internal static JsonElement Citation(IReadOnlyDictionary<string, string> attributes, string target)
    {
        string raw = attributes.GetValueOrDefault("SECTIONS", ""), recommendation = attributes.GetValueOrDefault("RECOMMENDATION", "");
        string[]? keys = References(raw);
        string family = string.Equals(target, "NS10-ed3", StringComparison.Ordinal) ? "NS1.0" : "XML1.0";
        string qualification = keys is null ? "ambiguous" : keys.Length == 0 ? raw.Length == 0 ? "unmapped" : "section-only" : !string.Equals(recommendation, family, StringComparison.Ordinal) || !string.Equals(attributes.GetValueOrDefault("VERSION", "1.0"), "1.0", StringComparison.Ordinal) ? "historical-or-other-recommendation" : "historical-or-edition-unspecified";
        var result = new Dictionary<string, object?>(StringComparer.Ordinal) { ["RawSections"] = raw, ["ProductionKeys"] = keys, ["ExactRuleKeys"] = Array.Empty<string>(), ["Qualification"] = qualification };
        if (string.Equals(target, "XML10-ed5", StringComparison.Ordinal) && keys is { Length: > 0 })
        {
            var names = new Dictionary<string, string>(StringComparer.Ordinal);
            for (int i = 0; i < HistoricalNames.Length; i++)
            {
                string key = FormattableString.Invariant($"{84 + i}");
                if (keys.Contains(key, StringComparer.Ordinal)) names.Add(key, HistoricalNames[i]);
            }
            result["OriginalEditionNames"] = names;
        }
        return JsonSerializer.SerializeToElement(result);
    }

    internal static void CheckRegistry(JsonElement registry)
    {
        var profiles = registry.GetProperty("Profiles").EnumerateArray().ToArray();
        (profiles.Select(p => Get(p, "Id"))).ToArray().ShouldBe((new[] { "XML10-ed5", "NS10-ed3", "XML10-ed4" }).ToArray());
        foreach (var (profile, expectedCounts, hash) in new[]
        {
            (profiles[0], new Dictionary<string, int>(StringComparer.Ordinal) { ["production"] = 79, ["WFC"] = 12, ["VC"] = 26 }, "2f155711b3a5bd3a06bbc5350740ec852f8bd71c5ae8bbc7ddd99c1735da0a77"),
            (profiles[1], new Dictionary<string, int>(StringComparer.Ordinal) { ["production"] = 19, ["NSC"] = 4 }, "7e7c50feaa7343d437c14e747dd599ede09c78165aec7b1acd38286fddfa1b5d"),
            (profiles[2], new Dictionary<string, int>(StringComparer.Ordinal) { ["production"] = 84, ["WFC"] = 12, ["VC"] = 26 }, "1c417145ea53b1e9016c35a601309d7757083c3df29cfd2436fe110cdeb32ace")
        })
        {
            var rules = profile.GetProperty("Rules").EnumerateArray().ToArray();
            Expect(JsonSerializer.SerializeToElement(new { Counts = rules.GroupBy(r => Get(r, "Kind"), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal) }), "Counts", expectedCounts);
            rules.Select(r => (Get(r, "Kind"), Get(r, "Key"))).Distinct().Count().ShouldBe(rules.Length);
            rules.Select(r => Get(r, "Anchor")).Distinct(StringComparer.Ordinal).Count().ShouldBe(rules.Length);
            CanonicalHash(profile).ShouldBe(hash);
        }
    }

    internal static JsonElement EvidenceSummary(JsonElement profile)
    {
        var cases = profile.GetProperty("Cases").EnumerateArray().ToArray();
        static string Status(JsonElement c) => Get(c.GetProperty("Observation"), "Status");
        static bool Linked(JsonElement c) => c.GetProperty("CuratedFixtureEvidence").GetArrayLength() != 0;
        return JsonSerializer.SerializeToElement(new
        {
            StatusCounts = cases.GroupBy(Status, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => new { Status = g.Key, WithCuratedFixtureEvidence = g.Count(Linked), WithoutCuratedFixtureEvidence = g.Count(c => !Linked(c)) }),
            FailIds = cases.Where(c => string.Equals(Status(c), "fail", StringComparison.Ordinal)).Select(c => Get(c, "Id")),
            HarnessErrorIds = cases.Where(c => string.Equals(Status(c), "harness-error", StringComparison.Ordinal)).Select(c => Get(c, "Id")),
            RulesWithoutCuratedFixtureIds = profile.GetProperty("Rules").EnumerateArray().Where(r => r.GetProperty("CuratedFixtureIds").GetArrayLength() == 0).OrderBy(r => Get(r, "Kind"), StringComparer.Ordinal).ThenBy(r => Get(r, "Key"), StringComparer.Ordinal).Select(r => new { Kind = Get(r, "Kind"), Key = Get(r, "Key") })
        });
    }

    internal static void CheckActual(JsonElement matrix, string reportHash, CanonicalCorpusAudit.Original[] originals, JsonElement catalog, JsonElement overlay, MatrixArchiveVerification archive, string directory, bool live = true)
    {
        bool candidate = matrix.TryGetProperty("ProductionPolicy", out _);
        if (candidate) ProductionTransportAudit.Validate(matrix, false, true, originals, catalog, overlay, archive, live);
        string registryPath = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/rules/registry.json");
        byte[] raw = ReadBounded(registryPath, 1048576); using var doc = ReadReportBytes(raw); CheckRegistry(doc.RootElement);
        var (_, _, links) = RuleIndexCoverageAudit.LoadLinks(originals);
        var pins = RuleIndexCuratedAudit.Load(originals, archive, RuleIndexOriginalCorpusTests.LoadOriginalIdentities(originals, archive), links);
        var index = Build(matrix, doc.RootElement, originals, pins, archive, overlay);
        var bindings = candidate ? RuleIndexArchiveAudit.CheckActual(matrix, originals, archive, overlay, directory, inventory: false, firstBinding: index.GetProperty("ArchiveBinding")) :
            new[] { RuleIndexArchiveAudit.Bind(matrix, originals, archive, overlay, fixtureOutputs: false, verifySnapshot: false), RuleIndexArchiveAudit.Bind(matrix, originals, archive, overlay, fixtureOutputs: true, verifySnapshot: false) };
        CheckFinite(index, candidate);
        foreach (int binding in candidate ? new[] { 0, 1 } : new[] { -1, 0, 1 })
        foreach (bool includeSummary in new[] { false, true })
        {
            string name = "rule-index-" + (binding == -1 ? "unbound" : binding == 0 ? "bound" : "outputs") + (includeSummary ? "-summary" : "") + ".json";
            WriteIndex(Path.Combine(directory, name), index, reportHash, Hash(raw), includeSummary, binding >= 0 ? bindings[binding] : null);
        }
        if (live && candidate) RuleIndexValidationContractTests.Check(matrix, doc.RootElement, originals, pins, archive, overlay, directory);
    }

    // API projection with the index's own admission rules, independent of the
    // finite actual-report outcome/signature checks and transport comparator.
    internal static JsonElement Build(JsonElement matrix, JsonElement registry, CanonicalCorpusAudit.Original[] originals, IReadOnlyDictionary<string, RuleIndexCuratedAudit.Pin> pins, MatrixArchiveVerification? archive, JsonElement overlay, bool fixtureOutputs = false)
    {
        bool candidate = matrix.TryGetProperty("ProductionPolicy", out _);
        JsonElement? binding = null;
        if (candidate)
        {
            (archive is not null).ShouldBeTrue("candidate index requires a real pinned archive");
            RuleIndexValidation.CheckCandidate(matrix, originals);
            binding = RuleIndexArchiveAudit.Bind(matrix, originals, archive!, overlay, fixtureOutputs, verifySnapshot: true);
        }
        else CheckLegacyAdmission(matrix);
        var profiles = RuleIndexValidation.CheckRegistry(registry);
        var projections = new List<JsonElement>();
        var snapshotHashes = matrix.GetProperty("Provenance").GetProperty("SelectedSnapshot").GetProperty("Members").EnumerateArray().Select(m => Get(m, "Sha256")).ToHashSet(StringComparer.Ordinal);
        foreach (var profile in profiles)
        {
            string target = Get(profile, "Id");
            var row = matrix.GetProperty("Rows").EnumerateArray().Where(r => string.Equals(Get(r.GetProperty("Profile"), "Id"), target, StringComparison.Ordinal)).ShouldHaveSingleItem();
            Expect(row.GetProperty("Profile"), "ProcessingCombination", "XML10-ed5/NS10-ed3"); Equal(profile.GetProperty("RecommendationUri"), row.GetProperty("Profile").GetProperty("RecommendationUri"));
            var observations = row.GetProperty("Results").EnumerateArray().ToArray(); observations.Length.ShouldBe(originals.Length);
            var registryRules = profile.GetProperty("Rules").EnumerateArray().Select(r => new RuleIndexCoverageAudit.Rule(Get(r, "Kind"), Get(r, "Key"))).ToHashSet();
            var cases = observations.Select((c, ordinal) =>
            {
                var original = originals[ordinal]; Expect(c, "Id", original.Id); Expect(c, "Ordinal", ordinal + 1); Expect(c, "Attributes", original.Attributes);
                ProductionTransportAudit.CheckStatus(c, target);
                if (c.GetProperty("InputSha256").GetString() is { } sha) snapshotHashes.ShouldContain(sha, StringComparer.Ordinal);
                var evidence = RuleIndexCuratedAudit.Project(pins, c, target, registryRules);
                return new { Id = original.Id, Attributes = c.GetProperty("Attributes"), Citation = Citation(original.Attributes, target), Observation = new[] { "Status", "ExecutionStatus", "InputSha256", "CoverageStatus", "CoverageReason", "Reason" }.ToDictionary(k => k, k => c.GetProperty(k), StringComparer.Ordinal), CuratedFixtureEvidence = evidence, Evaluation = candidate ? c.GetProperty("ProductionEvaluation") : (JsonElement?)null };
            }).ToArray();
            var rules = profile.GetProperty("Rules").EnumerateArray().Select(r =>
            {
                string kind = Get(r, "Kind"), key = Get(r, "Key");
                return new { Kind = kind, Key = key, CuratedFixtureIds = cases.Where(c => c.CuratedFixtureEvidence.Any(e => string.Equals(Get(e, "Kind"), kind, StringComparison.Ordinal) && string.Equals(Get(e, "Key"), key, StringComparison.Ordinal))).Select(c => c.Id).ToArray(), ExplicitCitationIds = cases.Where(c => string.Equals(kind, "production", StringComparison.Ordinal) && c.Citation.GetProperty("ExactRuleKeys").EnumerateArray().Any(k => string.Equals(k.GetString(), key, StringComparison.Ordinal))).Select(c => c.Id).ToArray() };
            }).ToArray();
            var fullRules = profile.GetProperty("Rules").EnumerateArray().Zip(rules, (r, link) =>
            {
                var fields = r.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal); fields.Add("ExplicitCitationIds", link.ExplicitCitationIds); fields.Add("CuratedFixtureIds", link.CuratedFixtureIds); return fields;
            }).ToArray();
            var fullCases = cases.Select(c =>
            {
                var fields = new Dictionary<string, object?>(StringComparer.Ordinal) { ["Id"] = c.Id, ["Attributes"] = c.Attributes, ["Citation"] = c.Citation, ["Observation"] = c.Observation, ["CuratedFixtureEvidence"] = c.CuratedFixtureEvidence };
                if (candidate) fields.Add("ProductionEvaluation", c.Evaluation!.Value); return fields;
            }).ToArray();
            projections.Add(JsonSerializer.SerializeToElement(new { Id = target, RecommendationUri = profile.GetProperty("RecommendationUri"), SourceSha256 = profile.GetProperty("SourceSha256"), Rules = fullRules, Cases = fullCases }));
        }
        var report = new Dictionary<string, object?>(StringComparer.Ordinal)
        { ["SchemaVersion"] = 1,
            ["Claim"] = "Corpus citations and supplied matrix observations only; no conformance claim. Production citations do not establish WFC/VC/NSC evidence. Provenance flags are input assertions, not independent source/binary authentication. Shared execution is not independent rule testing.",
            ["EngineIdentity"] = matrix.GetProperty("EngineIdentity"), ["ProcessingAxes"] = matrix.GetProperty("ProcessingAxes") };
        if (matrix.TryGetProperty("RoutingContract", out var routing)) { report.Add("RoutingContract", routing); report.Add("EngineLabelSemantics", matrix.GetProperty("EngineLabelSemantics")); }
        if (candidate) foreach (string key in new[] { "ProductionPolicy", "ProductionStructuredOutcomes", "Baseline" }) report.Add(key, matrix.GetProperty(key));
        if (binding is { } bound) report.Add("ArchiveBinding", bound);
        report.Add("Profiles", projections); return JsonSerializer.SerializeToElement(report);
    }

    internal static void BuildAndWrite(string path, JsonElement matrix, string matrixHash, JsonElement registry, string registryHash, CanonicalCorpusAudit.Original[] originals, IReadOnlyDictionary<string, RuleIndexCuratedAudit.Pin> pins, MatrixArchiveVerification? archive, JsonElement overlay, bool fixtureOutputs = false, bool summary = false, int outputLimit = 32 * 1024 * 1024)
    {
        (!fixtureOutputs || archive is not null).ShouldBeTrue("fixture outputs require archive");
        var index = Build(matrix, registry, originals, pins, archive, overlay, fixtureOutputs);
        JsonElement? binding = archive is not null && !index.TryGetProperty("ArchiveBinding", out _) ? RuleIndexArchiveAudit.Bind(matrix, originals, archive, overlay, fixtureOutputs, verifySnapshot: false) : null;
        WriteIndex(path, index, matrixHash, registryHash, summary, binding, outputLimit);
    }

    internal static void WriteIndex(string path, JsonElement index, string matrixHash, string registryHash, bool summary, JsonElement? binding = null, int limit = 32 * 1024 * 1024)
    {
        var result = index.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal);
        result.Add("Inputs", new { MatrixSha256 = matrixHash, RegistrySha256 = registryHash });
        if (summary) result["Profiles"] = index.GetProperty("Profiles").EnumerateArray().Select(p =>
        {
            var fields = p.EnumerateObject().ToDictionary(e => e.Name, e => e.Value, StringComparer.Ordinal); fields.Add("EvidenceSummary", EvidenceSummary(p)); return fields;
        }).ToArray();
        if (binding is { } bound) result["ArchiveBinding"] = bound;
        byte[] encoded = JsonSerializer.SerializeToUtf8Bytes(result); encoded.Length.ShouldBeInRange(1,limit);
        using var file = new FileStream(path, FileMode.CreateNew); file.Write(encoded);
    }

    private static void CheckFinite(JsonElement index, bool candidate)
    {
        int i = 0;
        foreach (var profile in index.GetProperty("Profiles").EnumerateArray())
        {
            var cases = profile.GetProperty("Cases").EnumerateArray().ToArray(); var rules = profile.GetProperty("Rules").EnumerateArray().ToArray();
            rules.ShouldAllMatch(r => r.GetProperty("ExplicitCitationIds").EnumerateArray().ShouldBeEmpty()); rules.Length.ShouldBe(i == 0 ? 117 : 23);
            CanonicalHash(JsonSerializer.SerializeToElement(cases.Select(c => new { Id = Get(c, "Id"), Citation = c.GetProperty("Citation") }))).ShouldBe(i == 0 ? "b35aebb0c96845031d4408b0c687aea2169e7c3740958d1176f4763edc76db20" : "5c0096a821193da03e09c1202a0c065f24a9dddbc8bdacb9a26303ca4d07af9d");
            CanonicalHash(JsonSerializer.SerializeToElement(cases.Select(c => new { Id = Get(c, "Id"), CuratedFixtureEvidence = c.GetProperty("CuratedFixtureEvidence").EnumerateArray().Select(e => new { Kind = Get(e, "Kind"), Key = Get(e, "Key") }) }))).ShouldBe(i == 0 ? "c11a029d25a0bf2885558b04dcbc6505a34993c07ccfd3dd3d7db9653f446463" : "be52cefe6eb10af56edae3cb738043168f243d5beae793d89d47470119f74ea6");
            CanonicalHash(JsonSerializer.SerializeToElement(cases.Select(c => new { Id = Get(c, "Id"), CuratedFixtureEvidence = c.GetProperty("CuratedFixtureEvidence") }))).ShouldBe(i == 0 ? "760e32f60f784578055cc9abd17b006cd79f083ea83a84733e0a1dfedca788b8" : "f9650ba70e4f83645f0f0d4d3634ed59662a7701a41375b69eedd13e3d93b012");
            CanonicalHash(EvidenceSummary(profile)).ShouldBe(i == 0 ? candidate ? "3ba3ad636766bee1d7de626edcc399ac2309551e88291e69f53438a1e4b8cfb6" : "fe44063a83ddd00649c246c4823ab0287aefef4d41260dd6acddd3a61b494d17" : "3ae6e3edc3122f90448fd242466accf59253fe311edf50fca3a8cd9bf345a902"); i++;
        }
    }

    internal static void CheckLegacyAdmission(JsonElement matrix)
    {
        matrix.TryGetProperty("ProductionPolicy", out _).ShouldBeFalse(); Expect(matrix, "Mode", "edition-matrix"); Expect(matrix, "Engine", "production"); Expect(matrix, "Transport", "Stream");
        var axes = matrix.GetProperty("ProcessingAxes");
        foreach (var (key, value) in new[] { ("Xml", "XML10-ed5"), ("Namespaces", "NS10-ed3"), ("Validation", "nonvalidating"), ("NamespaceProcessing", "aware"), ("Dtd", "internal-allowed"), ("ExternalResolution", "denied"), ("Source", "retained-local-snapshot-bytes"), ("Transport", "original-byte-stream-bom-and-declaration") }) Expect(axes, key, value);
        Expect(axes, "CompleteProfile", false);
        var provenance = matrix.GetProperty("Provenance"); var baseline = matrix.GetProperty("Baseline");
        // Exact provenance gate before reading the snapshot or source oracle.
        // The unauthenticated smoke lacks SelectedSnapshot entirely.
        static bool IsTrue(JsonElement value, string key) => value.TryGetProperty(key, out var flag) && flag.ValueKind == JsonValueKind.True;
        (string.Equals(Get(matrix, "ManifestSha256"), "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52", StringComparison.Ordinal) &&
            provenance.TryGetProperty("ArchiveSha256", out var archiveHash) && archiveHash.ValueKind == JsonValueKind.String && string.Equals(archiveHash.GetString(), CanonicalCorpusAudit.ArchiveHash, StringComparison.Ordinal) &&
            IsTrue(provenance, "MatchesPinnedArchive") && IsTrue(provenance, "SelectedSnapshotVerified") && IsTrue(baseline, "IdentityVerified") &&
            provenance.TryGetProperty("SelectedSnapshot", out var assertedSnapshot) && IsTrue(assertedSnapshot, "Verified")).ShouldBeTrue("unverified matrix provenance assertions");
        var snapshot = provenance.GetProperty("SelectedSnapshot");
        foreach (string field in new[] { "IdentityVerified", "OrderedIdsVerified", "EffectiveTestAttributesVerified" }) Expect(baseline.GetProperty("HistoricalIdentity"), field, true);
        var identity = matrix.GetProperty("EngineIdentity"); Expect(identity, "Engine", "production"); var components = identity.GetProperty("Components").EnumerateArray().ToArray();
        if (ReaderRoutingAudit.Matrix(matrix, "historical", live: false) is null)
        {
            if (identity.TryGetProperty("OwnedExceptionType", out _))
            { Expect(identity, "OwnedExceptionType", "CoreXml.XmlProcessingException"); (components.Prepend(identity.GetProperty("Tool")).Select(c => Get(c, "Role"))).ToArray().ShouldBe((new[] { "XmlConformance", "production-secure-wrapper", "System.Xml-parser" }).ToArray()); }
        }
        foreach (var component in components.Prepend(identity.GetProperty("Tool")))
        { Get(component, "Sha256").ShouldMatch("^[0-9a-f]{64}$"); Expect(component, "HashStatus", "observed-on-disk-file-not-verified-loaded-image"); }
        var members = snapshot.GetProperty("Members").EnumerateArray().ToArray(); members.Length.ShouldBeInRange(0,10000); members.Select(m => Get(m, "Member")).Distinct(StringComparer.Ordinal).Count().ShouldBe(members.Length);
        foreach (var m in members) { m.GetProperty("Bytes").GetInt64().ShouldBeInRange(0,128 * 1024 * 1024); Get(m, "Sha256").ShouldMatch("^[0-9a-f]{64}$"); }
    }
}
