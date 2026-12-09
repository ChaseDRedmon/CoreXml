using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Sdk;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;

namespace SystemTextXml.Tests;

// Original-byte Fourth matrix policy, applicability and transport audit. The
// independent catalog mapping and finite positive rules are not parser oracles.
internal static class FourthMatrixAudit
{
    private const string ManifestHash = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    private const string Rationale = "Authenticated 2013 corpus: W3C release notes explain Fifth Edition tagging; IBM README identifies XML 1.0 and XMLTEST is dated 1998. Exact frozen cohort attributed only to XML 1.0 editions 1–4; original VERSION remains absent.";
    private const int CaseLimit = 16 * 1024 * 1024;
    private const int FileLimit = 4 * 1024 * 1024;
    private static readonly string[] OverlayIds = ["hst-bh-001", "hst-bh-002", "hst-bh-003", "hst-bh-004", "hst-bh-005", "hst-bh-006", "hst-lhs-007", "hst-lhs-008", "hst-lhs-009"];
    private static readonly string[] ComparisonFields = ["Ordinal", "Id", "Attributes", "InputSha256", "Status", "ExecutionStatus", "CoverageStatus", "CoverageReason", "OriginalCoverageStatus", "OriginalCoverageReason", "ProductionEvaluation", "Reason"];
    internal sealed record FileIdentity(string Member, int Bytes, string Sha256);
    internal sealed record Verified(JsonElement[] Observations, Dictionary<string, int> Counts, IReadOnlyDictionary<string, FileIdentity> Members);

    internal static void Run(string ordinaryPath, string[] args, string root, string archivePath, string overlayPath, string directory)
    {
        string cappedPath = Path.Combine(directory, "fourth-capped.json"); string[] cappedArgs = (string[])args.Clone(); cappedArgs[2] = cappedPath;
        Assert.Equal(0, EditionMatrix.Run([.. cappedArgs, "--production-short-read"]));
        string registryPath = Path.Combine(CorpusRepository.Root, "tools/XmlConformance/rules/registry.json");
        AuditPair(archivePath, ordinaryPath, cappedPath, registryPath, root, overlayPath, directory, live: true);
        FourthMatrixAuditContractTests.CheckPreflight(archivePath, ordinaryPath, cappedPath, registryPath, root, overlayPath, directory);
    }

    // Trusted local report lane. Authenticate before reading either report, and
    // validate the entire pair and index before creating any output.
    internal static void AuditPair(string archivePath, string ordinaryPath, string cappedPath, string registryPath, string root, string overlayPath, string directory, bool live = false)
    {
        using var archive = new MatrixArchiveVerification(archivePath, CanonicalCorpusAudit.ArchiveHash);
        var (originals, catalog) = CanonicalCorpusAudit.BindCatalog(Path.Combine(root, "xmlconf.xml"), archive); var overlay = CanonicalCorpusAudit.Overlay(overlayPath);
        byte[] ordinaryBytes = ReadBounded(ordinaryPath, CanonicalCorpusAudit.ReportLimit), cappedBytes = ReadBounded(cappedPath, CanonicalCorpusAudit.ReportLimit);
        using var ordinaryDoc = ReadReportBytes(ordinaryBytes); using var cappedDoc = ReadReportBytes(cappedBytes);
        var ordinary = ordinaryDoc.RootElement; var capped = cappedDoc.RootElement;
        var first = Verify(ordinary, false, originals, catalog, overlay, archive, live); var second = Verify(capped, true, originals, catalog, overlay, archive, live);
        var summary = Summary(ordinary, capped, first, second);
        byte[] registry = ReadBounded(registryPath, CanonicalCorpusAudit.ReportLimit); using var registryDoc = ReadReportBytes(registry);
        var inputs = JsonSerializer.SerializeToElement(new { OrdinarySha256 = Hash(ordinaryBytes), CappedSha256 = Hash(cappedBytes), RegistrySha256 = Hash(registry), ArchiveSha256 = archive.Sha256 });
        var index = PositiveIndex(ordinary, capped, originals, catalog, first.Members, registryDoc.RootElement, inputs);
        if (live) FourthMatrixAuditContractTests.CheckPositiveIndex(ordinary, capped, originals, catalog, first.Members, registryDoc.RootElement, inputs, index);
        byte[] summaryBytes = JsonSerializer.SerializeToUtf8Bytes(summary), indexBytes = JsonSerializer.SerializeToUtf8Bytes(index);
        Assert.InRange(indexBytes.Length, 1, 32 * 1024 * 1024); Assert.InRange(summaryBytes.Length, 1, 32 * 1024 * 1024);
        string summaryPath = Path.Combine(directory, "fourth-summary.json"), indexPath = Path.Combine(directory, "fourth-rule-index.json");
        if (File.Exists(summaryPath) || File.Exists(indexPath)) throw new IOException("Fourth output already exists.");
        Directory.CreateDirectory(directory);
        Write(indexPath, indexBytes); Write(summaryPath, summaryBytes);
        static void Write(string path, byte[] bytes) { using var file = new FileStream(path, FileMode.CreateNew); file.Write(bytes); }
    }

    internal static int Compare(JsonElement[] ordinary, JsonElement[] capped)
    {
        Assert.Equal(ordinary.Length, capped.Length);
        return ordinary.Zip(capped).Count(p => ComparisonFields.Any(field => !Equivalent(p.First.GetProperty(field), p.Second.GetProperty(field))));
    }

    internal static JsonElement Summary(JsonElement ordinary, JsonElement capped, Verified first, Verified second)
    {
        int differences = Compare(first.Observations, second.Observations);
        foreach (string field in new[] { "EngineIdentity", "RoutingContract", "EngineLabelSemantics" })
        {
            bool a = ordinary.TryGetProperty(field, out var left), b = capped.TryGetProperty(field, out var right);
            if (a != b || a && !Equivalent(left, right)) differences++;
        }
        if (!Equivalent(ordinary.GetProperty("Provenance").GetProperty("SelectedSnapshot"), capped.GetProperty("Provenance").GetProperty("SelectedSnapshot"))) differences++;
        int mismatches = first.Counts.GetValueOrDefault("fail") + second.Counts.GetValueOrDefault("fail"), failures = first.Counts.GetValueOrDefault("harness-error") + second.Counts.GetValueOrDefault("harness-error");
        Assert.Equal(0, differences); Assert.Equal(0, mismatches); Assert.Equal(0, failures);
        return JsonSerializer.SerializeToElement(new { IntegrityFailures = 0, ObservedMismatches = mismatches, HarnessFailures = failures, TransportDifferences = differences, OrdinaryCounts = first.Counts, CappedCounts = second.Counts,
            Scope = "Bounded original-byte syntax observations only; exclusions and nonexecution are not passes; no full compliance claim." });
    }

    internal static Verified Verify(JsonElement report, bool capped, CanonicalCorpusAudit.Original[] originals, JsonElement catalog, JsonElement overlay, MatrixArchiveVerification archive, bool live = true)
    {
        string? exceptionType = CheckPolicy(report, capped, live); Assert.Equal(JsonValueKind.Object, report.GetProperty("EngineIdentity").ValueKind);
        Equal(overlay, report.GetProperty("AppliedOverlay")); Expect(report, "HistoricalEditionAdjudication", new { CohortSha256 = "14e0293032c394d0a9da3d8efa8db8c3e5b46b14cab4793f92f8daa2e1cc9d93", Cases = 309, Rationale, Scope = "Applicability only; no historical execution mode or new passes" });
        Expect(report, "BehaviorSelection", "all-applicable"); Assert.Empty(report.GetProperty("SelectedCases").EnumerateArray()); Expect(report, "ManifestSha256", ManifestHash);
        var baseline = report.GetProperty("Baseline"); Expect(baseline, "ExpectedCases", 2585); Expect(baseline, "ActualCases", 2585); Expect(baseline, "CountMatches", true);
        Assert.Equal(309, originals.Count(o => Cohort(o.Attributes))); VerifyExplicitProvenance(originals);
        var provenance = report.GetProperty("Provenance"); Expect(provenance, "ArchiveSha256", CanonicalCorpusAudit.ArchiveHash); Expect(provenance, "MatchesPinnedArchive", true); Expect(provenance, "SelectedSnapshotVerified", true);
        var snapshot = provenance.GetProperty("SelectedSnapshot"); Expect(snapshot, "Verified", true); Expect(snapshot, "OverlayControlExcluded", true); Expect(snapshot, "ArchiveMemberPrefix", "xmlconf/"); Expect(snapshot, "ArchiveMembers", 3697);
        var required = catalog.GetProperty("Members").EnumerateArray().Select(m => Get(m, "Member")).Concat(new[] { "xmlconf/xmlconf.xml", "xmlconf/ibm/ibm_oasis_readme.txt", "xmlconf/xmltest/readme.html" }).ToHashSet(StringComparer.Ordinal);
        var suppliedMembers = snapshot.GetProperty("Members").EnumerateArray().ToArray();
        CheckCatalogMembers(suppliedMembers, required);
        var members = new Dictionary<string, FileIdentity>(StringComparer.Ordinal);
        foreach (var supplied in suppliedMembers)
        {
            string name = Get(supplied, "Member"); var entry = archive.GetFile(name); Assert.InRange(entry.Length, 0, FileLimit);
            using var stream = entry.Open(); byte[] bytes = new byte[checked((int)entry.Length)]; stream.ReadExactly(bytes); Assert.Equal(-1, stream.ReadByte());
            var identity = new FileIdentity(name, bytes.Length, Hash(bytes)); Equal(JsonSerializer.SerializeToElement(identity), supplied); Assert.True(members.TryAdd(name, identity));
        }
        Expect(snapshot, "Files", members.Count); Expect(snapshot, "Bytes", members.Values.Sum(i => (long)i.Bytes));
        Assert.True(required.IsSubsetOf(members.Keys));
        var matrix = report.GetProperty("Rows").EnumerateArray().ToArray(); Assert.Equal(Profiles, matrix.Select(r => Get(r.GetProperty("Profile"), "Id")), StringComparer.Ordinal);
        var all = new List<JsonElement>(); var unique = new HashSet<int>();
        foreach (var row in matrix)
        {
            string profile = Get(row.GetProperty("Profile"), "Id"); Expect(row, "Total", 2585); var cases = row.GetProperty("Results").EnumerateArray().ToArray(); Assert.Equal(2585, cases.Length); Assert.Equal(cases.Length, originals.Length);
            int applicable = 0; bool target = profile is "XML10-ed4" or "NS10-ed3";
            for (int i = 0; i < cases.Length; i++)
            {
                var test = cases[i]; var original = originals[i]; var attrs = original.Attributes; Expect(test, "Ordinal", i + 1); Expect(test, "Id", original.Id); Expect(test, "Attributes", attrs);
                bool cohort = Cohort(attrs); string coverage = Classification(profile, attrs, cohort); Expect(test, "CoverageStatus", coverage);
                if (cohort) { Expect(test, "OriginalCoverageStatus", Classification(profile, attrs, false)); Assert.Equal(JsonValueKind.String, test.GetProperty("OriginalCoverageReason").ValueKind); Assert.StartsWith(Rationale, Get(test, "CoverageReason"), StringComparison.Ordinal); }
                else Null(test, "OriginalCoverageStatus", "OriginalCoverageReason");
                bool attempted = test.GetProperty("InputSha256").ValueKind != JsonValueKind.Null; string status = Get(test, "Status");
                Assert.Contains(status, new[] { "pass", "fail", "policy-excluded", "unverified", "harness-error", "not-evaluated", "not-applicable", "optional", "unresolved" }, StringComparer.Ordinal);
                if (!string.Equals(coverage, "applicable", StringComparison.Ordinal)) { Assert.False(attempted); Assert.Contains(status, new[] { coverage, "harness-error" }, StringComparer.Ordinal); }
                else
                {
                    applicable++;
                    if (!target || !Selectable(attrs)) { Assert.False(attempted); Assert.Contains(status, new[] { "not-evaluated", "harness-error" }, StringComparer.Ordinal); }
                    else Assert.True(attempted || string.Equals(status, "harness-error", StringComparison.Ordinal));
                }
                if (attempted)
                {
                    string name = BindInput(test, original, members); required.Add(name); unique.Add(i + 1);
                }
                ValidateOutcome(test, exceptionType); all.Add(test);
            }
            Equal(JsonSerializer.SerializeToElement(cases.GroupBy(c => Get(c, "Status"), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal)), row.GetProperty("Counts"));
            if (target) Assert.Equal(string.Equals(profile, "XML10-ed4", StringComparison.Ordinal) ? 1604 : 48, applicable);
        }
        Assert.True(required.SetEquals(members.Keys), "Selected snapshot must be exactly consumed original catalog, provenance and input members");
        Expect(report, "Executions", unique.Count); Expect(report, "ReservedWork", (long)unique.Count * CaseLimit); Assert.Equal(1652, unique.Count);
        return new(all.ToArray(), all.GroupBy(c => Get(c, "Status"), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal), members);
    }

    internal static string? CheckPolicy(JsonElement report, bool capped, bool live = true)
    {
        Expect(report, "Mode", "edition-matrix"); Expect(report, "Engine", "production");
        bool marked = ReaderRoutingAudit.Matrix(report, "owned", live) is not null;
        var identity = report.TryGetProperty("EngineIdentity", out var supplied) ? supplied : default;
        string? exceptionType = identity.ValueKind == JsonValueKind.Object ? ProcessingExceptionType(identity) : null;
        Expect(report, "ProductionFourthEdition", true); Expect(report, "ProductionStructuredOutcomes", true);
        Expect(report, "Transport", "Public candidate original-byte " + (capped ? "nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16" : "Stream; strict UTF8/UTF16"));
        Expect(report, "ProcessingAxes", new { Xml = "XML10-ed4", Namespaces = "NS10-ed3", PairingAuthority = "harness-choice-not-w3c-required", NamespaceProcessing = "aware", NamespaceDisabled = "not-implemented", Validation = "nonvalidating", Validating = "not-implemented", Dtd = "bounded-internal-public-candidate", ExternalResolution = "denied", Source = "retained-local-snapshot-bytes",
            Transport = "public-candidate-original-byte-" + (capped ? "nonseekable-stream-max-3-bytes-per-read-strict-utf8-utf16" : "stream-strict-utf8-utf16"), SourceByteLimit = FileLimit, DocumentCharacterLimit = CaseLimit, OutputCharacterLimit = (int?)null, ElementDepthLimit = 1024, EntityCharacterLimit = 1024 * 1024, EntityDepthLimit = 64, ContentModelDepthLimit = 64, CompleteProfile = false });
        var policy = JsonSerializer.SerializeToElement(new { Reader = "XmlSerializerOptions.CreateReader(Stream)", AllowDtd = true, Parser = "Core candidate behind public production facade; not System.Xml byte parser", Encoding = "strict-utf8-utf16-bom-and-declaration", Dtd = "bounded-internal-only", ExternalResolution = "denied", UnresolvedValues = "denied", EntityDepthLimit = 64, ContentModelDepthLimit = 64, BufferSize = 4096, CompleteProfile = false, XmlEdition = "Fourth", ProcessingCombination = "XML10-ed4/NS10-ed3", Scope = "Public complete-value original-byte route; unresolved values including E13 remain policy-excluded" }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal);
        if (marked) policy.Add("ReaderBackend", "owned-core-reader"); else policy.Add("UseNativeReader", false);
        Expect(report, "ProductionPolicy", policy);
        foreach (var (field, value) in new (string, long)[] { ("CaseCharacters", CaseLimit), ("ExecutionLimit", 10000), ("WorkLimit", 10000L * CaseLimit), ("FileLimit", FileLimit), ("TotalLimit", 64 * 1024 * 1024), ("AttributeLimit", 1024 * 1024), ("ReportLimit", 64 * 1024 * 1024) }) Expect(report, field, value);
        foreach (string field in new[] { "ProductionEventPolicy", "ProductionDecodedPolicy", "DecodedPolicy", "OptionalEncodingProbe", "InternalDtdValidityProbe" }) if (report.TryGetProperty(field, out var value)) Assert.Equal(JsonValueKind.Null, value.ValueKind);
        return exceptionType;
    }

    internal static string? ProcessingExceptionType(JsonElement identity)
    {
        if (!identity.TryGetProperty("OwnedExceptionType", out _)) return null; // archived schema-only outcomes
        Expect(identity, "OwnedExceptionType", "System.Text.Xml.XmlProcessingException"); Expect(identity, "Engine", "production");
        Assert.Equal(new[] { "XmlConformance", "production-public-candidate-reader", "System.Xml-support-not-production-parser" }, new[] { identity.GetProperty("Tool") }.Concat(identity.GetProperty("Components").EnumerateArray()).Select(c => Get(c, "Role")), StringComparer.Ordinal);
        return "System.Text.Xml.XmlProcessingException";
    }

    internal static void ValidateOutcome(JsonElement test, string? exceptionType = "System.Text.Xml.XmlProcessingException")
    {
        string status = Get(test, "Status"); var evidence = test.GetProperty("ProductionEvaluation"); bool attempted = test.GetProperty("InputSha256").ValueKind != JsonValueKind.Null;
        Expect(test, "ExecutionStatus", !attempted ? "not-run" : status switch { "pass" => "pass", "fail" => "mismatch", "policy-excluded" => "policy-excluded", _ => "indeterminate" });
        if (!attempted || string.Equals(status, "harness-error", StringComparison.Ordinal))
        { Assert.Equal(JsonValueKind.Null, evidence.ValueKind); if (!attempted) Assert.DoesNotContain(status, new[] { "pass", "fail" }, StringComparer.Ordinal); return; }
        Fields(evidence, "Outcome", "ExceptionType", "LineNumber", "LinePosition", "SourceUri"); string outcome = Get(evidence, "Outcome"); Assert.Contains(outcome, new[] { "accepted-to-eof", "rejected", "policy-excluded", "incomplete" }, StringComparer.Ordinal);
        if (outcome is "accepted-to-eof" or "incomplete") Null(evidence, "ExceptionType", "LineNumber", "LinePosition", "SourceUri");
        else
        {
            string type = Get(evidence, "ExceptionType"); Assert.False(string.IsNullOrEmpty(type));
            if (exceptionType is not null)
            {
                Assert.Contains(type, new[] { exceptionType, string.Equals(outcome, "policy-excluded", StringComparison.Ordinal) ? "System.NotSupportedException" : "System.FormatException" }, StringComparer.Ordinal);
                if (string.Equals(type, exceptionType, StringComparison.Ordinal)) Assert.NotEqual(JsonValueKind.Null, evidence.GetProperty("LineNumber").ValueKind);
                else Null(evidence, "LineNumber", "LinePosition", "SourceUri");
            }
            foreach (string key in new[] { "LineNumber", "LinePosition" }) if (evidence.GetProperty(key).ValueKind != JsonValueKind.Null) Assert.InRange(evidence.GetProperty(key).GetInt32(), 0, int.MaxValue);
            Assert.Equal(evidence.GetProperty("LineNumber").ValueKind == JsonValueKind.Null, evidence.GetProperty("LinePosition").ValueKind == JsonValueKind.Null);
            Assert.Contains(evidence.GetProperty("SourceUri").ValueKind, new[] { JsonValueKind.Null, JsonValueKind.String });
        }
        string expected = outcome switch { "policy-excluded" => "policy-excluded", "incomplete" => "unverified", _ => ((string.Equals(outcome, "accepted-to-eof", StringComparison.Ordinal)) == (Get(test.GetProperty("Attributes"), "TYPE") is "valid" or "invalid")) ? "pass" : "fail" };
        Assert.Equal(expected, status);
    }

    private static string Attr(IReadOnlyDictionary<string, string> attrs, string key, string fallback = "") => attrs.GetValueOrDefault(key, fallback);
    private static string[] Words(string value) => value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    internal static void VerifyExplicitProvenance(CanonicalCorpusAudit.Original[] originals) => Assert.Equal(new[] { "rmt-014", "rmt-016", "rmt-019" }, originals.Where(o => string.Equals(Attr(o.Attributes, "RECOMMENDATION"), "XML1.1", StringComparison.Ordinal) && string.Equals(Attr(o.Attributes, "VERSION"), "1.0", StringComparison.Ordinal) && string.Equals(Attr(o.Attributes, "EDITION"), "1 2 3 4", StringComparison.Ordinal)).Select(o => o.Id).Order(StringComparer.Ordinal), StringComparer.Ordinal);

    internal static void CheckCatalogMembers(JsonElement[] members, HashSet<string> required)
    { var names = members.Select(m => Get(m, "Member")).ToArray(); Assert.Equal(names.Length, names.Distinct(StringComparer.Ordinal).Count()); Assert.True(required.IsSubsetOf(names)); }

    internal static string BindInput(JsonElement test, CanonicalCorpusAudit.Original original, IReadOnlyDictionary<string, FileIdentity> members)
    { string name = Member(original); Assert.True(members.TryGetValue(name, out var identity), $"Missing original member {name}"); Expect(test, "InputSha256", identity!.Sha256); return name; }

    internal static bool Cohort(IReadOnlyDictionary<string, string> attrs) => !attrs.ContainsKey("VERSION") && string.Equals(Attr(attrs, "EDITION"), "1 2 3 4", StringComparison.Ordinal);
    internal static bool Selectable(IReadOnlyDictionary<string, string> attrs)
    {
        string[] versions = Words(Attr(attrs, "VERSION")), editions = Words(Attr(attrs, "EDITION")); string recommendation = Attr(attrs, "RECOMMENDATION");
        return !(recommendation.StartsWith("NS1.1", StringComparison.Ordinal) || versions.Length != 0 && !versions.Contains("1.0") || versions.Length == 0 && string.Equals(recommendation, "XML1.1", StringComparison.Ordinal) || editions.Length != 0 && !editions.Contains("4") || editions.Length != 0 && versions.Length != 1 && !Cohort(attrs) || string.Equals(Attr(attrs, "NAMESPACE"), "no", StringComparison.Ordinal) || !string.Equals(Attr(attrs, "ENTITIES", "none"), "none", StringComparison.Ordinal) || Attr(attrs, "TYPE") is not ("valid" or "invalid" or "not-wf"));
    }
    internal static string Classification(string profile, IReadOnlyDictionary<string, string> attrs, bool cohort)
    {
        bool ns = profile.StartsWith("NS", StringComparison.Ordinal); string recommendation = Attr(attrs, "RECOMMENDATION", "XML1.0");
        string[] versions = cohort ? ["1.0"] : Words(Attr(attrs, "VERSION")), editions = Words(Attr(attrs, "EDITION"));
        if (ns != recommendation.StartsWith("NS", StringComparison.Ordinal)) return "not-applicable";
        if (ns)
        {
            string id = Attr(attrs, "ID"); bool shared = string.Equals(recommendation, "NS1.0-errata1e", StringComparison.Ordinal) && (id is "rmt-ns-e1.0-13a" or "rmt-ns-e1.0-13b" or "rmt-ns-e1.0-13c") && string.Equals(Attr(attrs, "SECTIONS"), "NE13", StringComparison.Ordinal) && string.Equals(Attr(attrs, "TYPE"), "not-wf", StringComparison.Ordinal) && string.Equals(Attr(attrs, "URI"), "NE13" + id[^1] + ".xml", StringComparison.Ordinal) && !attrs.ContainsKey("VERSION") && !attrs.ContainsKey("EDITION");
            if (!shared && (string.Equals(recommendation, "NS1.1", StringComparison.Ordinal)) != profile.StartsWith("NS11", StringComparison.Ordinal)) return "not-applicable";
        }
        else
        {
            if (editions.Length != 0 && versions.Length != 1) return "unresolved";
            if (versions.Length != 0 && !versions.Contains(profile.StartsWith("XML10", StringComparison.Ordinal) ? "1.0" : "1.1")) return "not-applicable";
            if (editions.Length != 0 && !editions.Contains(profile[^1..])) return "not-applicable";
        }
        if (ns && editions.Length != 0 && versions.Length != 1) return "unresolved";
        if (string.Equals(Attr(attrs, "NAMESPACE", "yes"), "no", StringComparison.Ordinal) || !string.Equals(Attr(attrs, "ENTITIES", "none"), "none", StringComparison.Ordinal)) return "policy-excluded";
        return string.Equals(Attr(attrs, "TYPE"), "error", StringComparison.Ordinal) ? "optional" : "applicable";
    }
    internal static string Member(CanonicalCorpusAudit.Original original)
    {
        string member = original.InputMember!;
        if (!OverlayIds.Contains(original.Id)) return member;
        const string prefix = "xmlconf/eduni/namespaces/misc/"; Assert.StartsWith(prefix, member, StringComparison.Ordinal); return "xmlconf/eduni/misc/" + member[prefix.Length..];
    }

    internal static JsonElement PositiveIndex(JsonElement ordinary, JsonElement capped, CanonicalCorpusAudit.Original[] originals, JsonElement catalog, IReadOnlyDictionary<string, FileIdentity> identities, JsonElement registry, JsonElement inputs)
    {
        const string profileHash = "1c417145ea53b1e9016c35a601309d7757083c3df29cfd2436fe110cdeb32ace";
        var profile = Assert.Single(registry.GetProperty("Profiles").EnumerateArray(), p => string.Equals(Get(p, "Id"), "XML10-ed4", StringComparison.Ordinal)); Assert.Equal(profileHash, CanonicalHash(profile));
        byte[] raw = ReadBounded(Path.Combine(CorpusRepository.Root, "tools/XmlConformance/rules/fourth-positive-fixtures.json"), 1024 * 1024); Assert.Equal("45f0eabb2bdb6929ea09b963b187b03174c488c69188159f313af20946f572a5", Hash(raw));
        using var pinDoc = JsonDocument.Parse(raw); var pins = pinDoc.RootElement; Expect(pins, "Schema", "stx-fourth-positive-fixture-projection-v1"); Expect(pins, "ProfileSha256", profileHash); Expect(pins, "CaseCount", 21);
        var ruleList = profile.GetProperty("Rules").EnumerateArray().ToArray(); var fixtureIds = ruleList.ToDictionary(r => (Get(r, "Kind"), Get(r, "Key")), _ => new List<string>());
        var first = Target(ordinary); var second = Target(capped); var cases = new List<Dictionary<string, object?>>();
        foreach (var pin in pins.GetProperty("Cases").EnumerateArray())
        {
            string id = Get(pin, "Id"), member = Get(pin, "Member"); var original = Assert.Single(originals, o => string.Equals(o.Id, id, StringComparison.Ordinal)); Expect(pin, "Attributes", original.Attributes); Assert.Equal(Member(original), member);
            Assert.Contains(catalog.GetProperty("Members").EnumerateArray(), m => string.Equals(Get(m, "Member"), Get(pin, "Catalog"), StringComparison.Ordinal)); var identity = identities[member]; Expect(pin, "Sha256", identity.Sha256); Expect(pin, "Bytes", identity.Bytes);
            var a = Assert.Single(first, c => string.Equals(Get(c, "Id"), id, StringComparison.Ordinal)); var b = Assert.Single(second, c => string.Equals(Get(c, "Id"), id, StringComparison.Ordinal)); Equal(a, b);
            foreach (var observed in new[] { a, b })
            { Expect(observed, "Attributes", original.Attributes); Expect(observed, "InputSha256", identity.Sha256); Expect(observed, "CoverageStatus", "applicable"); Expect(observed, "Status", "pass"); Expect(observed, "ExecutionStatus", "pass"); Expect(observed.GetProperty("ProductionEvaluation"), "Outcome", "accepted-to-eof"); }
            foreach (var link in pin.GetProperty("CuratedFixtureEvidence").EnumerateArray())
            {
                string key = Get(link, "Key"), name = Get(link, "Name"); var rule = Assert.Single(ruleList, r => string.Equals(Get(r, "Kind"), "production", StringComparison.Ordinal) && string.Equals(Get(r, "Key"), key, StringComparison.Ordinal));
                Expect(rule, "Name", name); Expect(rule, "Anchor", "NT-" + name); Expect(link, "Anchor", "NT-" + name); Expect(link, "Kind", "production"); Expect(link, "Expectation", "production-satisfied"); Expect(link, "RequiresValidation", false); Nonempty(link, "Rationale");
                fixtureIds[("production", key)].Add(id);
            }
            Assert.Empty(pin.GetProperty("Citation").GetProperty("ExactRuleKeys").EnumerateArray());
            var projected = pin.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal); projected.Add("Ordinal", a.GetProperty("Ordinal")); projected.Add("OrdinaryObservation", a); projected.Add("CappedObservation", b); cases.Add(projected);
        }
        Assert.Equal(21, cases.Count); Assert.Equal(132, fixtureIds.Values.Sum(v => v.Count)); Assert.Equal(72, fixtureIds.Values.Count(v => v.Count > 0));
        var ordinals = cases.Select(c => ((JsonElement)c["Ordinal"]!).GetInt32()).ToArray(); Assert.Equal(ordinals.Order(), ordinals);
        var rules = ruleList.Select(r => { var value = r.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal); value.Add("CuratedFixtureIds", fixtureIds[(Get(r, "Kind"), Get(r, "Key"))]); return value; }).ToArray();
        return JsonSerializer.SerializeToElement(new { SchemaVersion = 1, Claim = "Finite reviewed fixture relevance and supplied bounded observations; not exact original citation attribution, isolated rule proof, validity or conformance.", Inputs = inputs,
            ProcessingAxes = new { Ordinary = ordinary.GetProperty("ProcessingAxes"), Capped = capped.GetProperty("ProcessingAxes") }, ProductionPolicy = ordinary.GetProperty("ProductionPolicy"), EngineIdentity = ordinary.GetProperty("EngineIdentity"), HistoricalEditionAdjudication = ordinary.GetProperty("HistoricalEditionAdjudication"),
            Profiles = new[] { new { Id = "XML10-ed4", RecommendationUri = Get(profile, "RecommendationUri"), SourceSha256 = Get(profile, "SourceSha256"), Rules = rules, Cases = cases } } });
        static JsonElement[] Target(JsonElement report) => Assert.Single(report.GetProperty("Rows").EnumerateArray(), r => string.Equals(Get(r.GetProperty("Profile"), "Id"), "XML10-ed4", StringComparison.Ordinal)).GetProperty("Results").EnumerateArray().ToArray();
    }
}
