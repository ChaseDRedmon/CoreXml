using System.Text.Json;
using System.Text.Json.Nodes;
using XmlConformance;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;

namespace CoreXml.Tests;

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
        EditionMatrix.Run([.. cappedArgs, "--production-short-read"]).ShouldBe(0);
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
        indexBytes.Length.ShouldBeInRange(1,32 * 1024 * 1024); summaryBytes.Length.ShouldBeInRange(1,32 * 1024 * 1024);
        string summaryPath = Path.Combine(directory, "fourth-summary.json"), indexPath = Path.Combine(directory, "fourth-rule-index.json");
        if (File.Exists(summaryPath) || File.Exists(indexPath)) throw new IOException("Fourth output already exists.");
        Directory.CreateDirectory(directory);
        Write(indexPath, indexBytes); Write(summaryPath, summaryBytes);
        static void Write(string path, byte[] bytes) { using var file = new FileStream(path, FileMode.CreateNew); file.Write(bytes); }
    }

    internal static int Compare(JsonElement[] ordinary, JsonElement[] capped)
    {
        capped.Length.ShouldBe(ordinary.Length);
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
        differences.ShouldBe(0); mismatches.ShouldBe(0); failures.ShouldBe(0);
        return JsonSerializer.SerializeToElement(new { IntegrityFailures = 0, ObservedMismatches = mismatches, HarnessFailures = failures, TransportDifferences = differences, OrdinaryCounts = first.Counts, CappedCounts = second.Counts,
            Scope = "Bounded original-byte syntax observations only; exclusions and nonexecution are not passes; no full compliance claim." });
    }

    internal static Verified Verify(JsonElement report, bool capped, CanonicalCorpusAudit.Original[] originals, JsonElement catalog, JsonElement overlay, MatrixArchiveVerification archive, bool live = true)
    {
        string? exceptionType = CheckPolicy(report, capped, live); report.GetProperty("EngineIdentity").ValueKind.ShouldBe(JsonValueKind.Object);
        Equal(overlay, report.GetProperty("AppliedOverlay")); Expect(report, "HistoricalEditionAdjudication", new { CohortSha256 = "14e0293032c394d0a9da3d8efa8db8c3e5b46b14cab4793f92f8daa2e1cc9d93", Cases = 309, Rationale, Scope = "Applicability only; no historical execution mode or new passes" });
        Expect(report, "BehaviorSelection", "all-applicable"); report.GetProperty("SelectedCases").EnumerateArray().ShouldBeEmpty(); Expect(report, "ManifestSha256", ManifestHash);
        var baseline = report.GetProperty("Baseline"); Expect(baseline, "ExpectedCases", 2585); Expect(baseline, "ActualCases", 2585); Expect(baseline, "CountMatches", true);
        originals.Count(o => Cohort(o.Attributes)).ShouldBe(309); VerifyExplicitProvenance(originals);
        var provenance = report.GetProperty("Provenance"); Expect(provenance, "ArchiveSha256", CanonicalCorpusAudit.ArchiveHash); Expect(provenance, "MatchesPinnedArchive", true); Expect(provenance, "SelectedSnapshotVerified", true);
        var snapshot = provenance.GetProperty("SelectedSnapshot"); Expect(snapshot, "Verified", true); Expect(snapshot, "OverlayControlExcluded", true); Expect(snapshot, "ArchiveMemberPrefix", "xmlconf/"); Expect(snapshot, "ArchiveMembers", 3697);
        var required = catalog.GetProperty("Members").EnumerateArray().Select(m => Get(m, "Member")).Concat(new[] { "xmlconf/xmlconf.xml", "xmlconf/ibm/ibm_oasis_readme.txt", "xmlconf/xmltest/readme.html" }).ToHashSet(StringComparer.Ordinal);
        var suppliedMembers = snapshot.GetProperty("Members").EnumerateArray().ToArray();
        CheckCatalogMembers(suppliedMembers, required);
        var members = new Dictionary<string, FileIdentity>(StringComparer.Ordinal);
        foreach (var supplied in suppliedMembers)
        {
            string name = Get(supplied, "Member"); var entry = archive.GetFile(name); entry.Length.ShouldBeInRange(0,FileLimit);
            using var stream = entry.Open(); byte[] bytes = new byte[checked((int)entry.Length)]; stream.ReadExactly(bytes); stream.ReadByte().ShouldBe(-1);
            var identity = new FileIdentity(name, bytes.Length, Hash(bytes)); Equal(JsonSerializer.SerializeToElement(identity), supplied); members.TryAdd(name, identity).ShouldBeTrue();
        }
        Expect(snapshot, "Files", members.Count); Expect(snapshot, "Bytes", members.Values.Sum(i => (long)i.Bytes));
        required.IsSubsetOf(members.Keys).ShouldBeTrue();
        var matrix = report.GetProperty("Rows").EnumerateArray().ToArray(); (matrix.Select(r => Get(r.GetProperty("Profile"), "Id"))).ToArray().ShouldBe((Profiles).ToArray());
        var all = new List<JsonElement>(); var unique = new HashSet<int>();
        foreach (var row in matrix)
        {
            string profile = Get(row.GetProperty("Profile"), "Id"); Expect(row, "Total", 2585); var cases = row.GetProperty("Results").EnumerateArray().ToArray(); cases.Length.ShouldBe(2585); originals.Length.ShouldBe(cases.Length);
            int applicable = 0; bool target = profile is "XML10-ed4" or "NS10-ed3";
            for (int i = 0; i < cases.Length; i++)
            {
                var test = cases[i]; var original = originals[i]; var attrs = original.Attributes; Expect(test, "Ordinal", i + 1); Expect(test, "Id", original.Id); Expect(test, "Attributes", attrs);
                bool cohort = Cohort(attrs); string coverage = Classification(profile, attrs, cohort); Expect(test, "CoverageStatus", coverage);
                if (cohort) { Expect(test, "OriginalCoverageStatus", Classification(profile, attrs, false)); test.GetProperty("OriginalCoverageReason").ValueKind.ShouldBe(JsonValueKind.String); Get(test, "CoverageReason").ShouldStartWith(Rationale,Shouldly.Case.Sensitive); }
                else Null(test, "OriginalCoverageStatus", "OriginalCoverageReason");
                bool attempted = test.GetProperty("InputSha256").ValueKind != JsonValueKind.Null; string status = Get(test, "Status");
                (new[] { "pass", "fail", "policy-excluded", "unverified", "harness-error", "not-evaluated", "not-applicable", "optional", "unresolved" }).Contains(status, StringComparer.Ordinal).ShouldBeTrue();
                if (!string.Equals(coverage, "applicable", StringComparison.Ordinal)) { attempted.ShouldBeFalse(); (new[] { coverage, "harness-error" }).Contains(status, StringComparer.Ordinal).ShouldBeTrue(); }
                else
                {
                    applicable++;
                    if (!target || !Selectable(attrs)) { attempted.ShouldBeFalse(); (new[] { "not-evaluated", "harness-error" }).Contains(status, StringComparer.Ordinal).ShouldBeTrue(); }
                    else (attempted || string.Equals(status, "harness-error", StringComparison.Ordinal)).ShouldBeTrue();
                }
                if (attempted)
                {
                    string name = BindInput(test, original, members); required.Add(name); unique.Add(i + 1);
                }
                ValidateOutcome(test, exceptionType); all.Add(test);
            }
            Equal(JsonSerializer.SerializeToElement(cases.GroupBy(c => Get(c, "Status"), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal)), row.GetProperty("Counts"));
            if (target) applicable.ShouldBe(string.Equals(profile, "XML10-ed4", StringComparison.Ordinal) ? 1604 : 48);
        }
        required.SetEquals(members.Keys).ShouldBeTrue("Selected snapshot must be exactly consumed original catalog, provenance and input members");
        Expect(report, "Executions", unique.Count); Expect(report, "ReservedWork", (long)unique.Count * CaseLimit); unique.Count.ShouldBe(1652);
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
        foreach (string field in new[] { "ProductionEventPolicy", "ProductionDecodedPolicy", "DecodedPolicy", "OptionalEncodingProbe", "InternalDtdValidityProbe" }) if (report.TryGetProperty(field, out var value)) value.ValueKind.ShouldBe(JsonValueKind.Null);
        return exceptionType;
    }

    internal static string? ProcessingExceptionType(JsonElement identity)
    {
        if (!identity.TryGetProperty("OwnedExceptionType", out _)) return null; // archived schema-only outcomes
        Expect(identity, "OwnedExceptionType", "CoreXml.XmlProcessingException"); Expect(identity, "Engine", "production");
        (new[] { identity.GetProperty("Tool") }.Concat(identity.GetProperty("Components").EnumerateArray()).Select(c => Get(c, "Role"))).ToArray().ShouldBe((new[] { "XmlConformance", "production-public-candidate-reader", "System.Xml-support-not-production-parser" }).ToArray());
        return "CoreXml.XmlProcessingException";
    }

    internal static void ValidateOutcome(JsonElement test, string? exceptionType = "CoreXml.XmlProcessingException")
    {
        string status = Get(test, "Status"); var evidence = test.GetProperty("ProductionEvaluation"); bool attempted = test.GetProperty("InputSha256").ValueKind != JsonValueKind.Null;
        Expect(test, "ExecutionStatus", !attempted ? "not-run" : status switch { "pass" => "pass", "fail" => "mismatch", "policy-excluded" => "policy-excluded", _ => "indeterminate" });
        if (!attempted || string.Equals(status, "harness-error", StringComparison.Ordinal))
        { evidence.ValueKind.ShouldBe(JsonValueKind.Null); if (!attempted) (new[] { "pass", "fail" }).Contains(status, StringComparer.Ordinal).ShouldBeFalse(); return; }
        Fields(evidence, "Outcome", "ExceptionType", "LineNumber", "LinePosition", "SourceUri"); string outcome = Get(evidence, "Outcome"); (new[] { "accepted-to-eof", "rejected", "policy-excluded", "incomplete" }).Contains(outcome, StringComparer.Ordinal).ShouldBeTrue();
        if (outcome is "accepted-to-eof" or "incomplete") Null(evidence, "ExceptionType", "LineNumber", "LinePosition", "SourceUri");
        else
        {
            string type = Get(evidence, "ExceptionType"); string.IsNullOrEmpty(type).ShouldBeFalse();
            if (exceptionType is not null)
            {
                (new[] { exceptionType, string.Equals(outcome, "policy-excluded", StringComparison.Ordinal) ? "System.NotSupportedException" : "System.FormatException" }).Contains(type, StringComparer.Ordinal).ShouldBeTrue();
                if (string.Equals(type, exceptionType, StringComparison.Ordinal)) evidence.GetProperty("LineNumber").ValueKind.ShouldNotBe(JsonValueKind.Null);
                else Null(evidence, "LineNumber", "LinePosition", "SourceUri");
            }
            foreach (string key in new[] { "LineNumber", "LinePosition" }) if (evidence.GetProperty(key).ValueKind != JsonValueKind.Null) evidence.GetProperty(key).GetInt32().ShouldBeInRange(0,int.MaxValue);
            (evidence.GetProperty("LinePosition").ValueKind == JsonValueKind.Null).ShouldBe(evidence.GetProperty("LineNumber").ValueKind == JsonValueKind.Null);
            (new[] { JsonValueKind.Null, JsonValueKind.String }).ShouldContain(evidence.GetProperty("SourceUri").ValueKind);
        }
        string expected = outcome switch { "policy-excluded" => "policy-excluded", "incomplete" => "unverified", _ => ((string.Equals(outcome, "accepted-to-eof", StringComparison.Ordinal)) == (Get(test.GetProperty("Attributes"), "TYPE") is "valid" or "invalid")) ? "pass" : "fail" };
        status.ShouldBe(expected);
    }

    private static string Attr(IReadOnlyDictionary<string, string> attrs, string key, string fallback = "") => attrs.GetValueOrDefault(key, fallback);
    private static string[] Words(string value) => value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
    internal static void VerifyExplicitProvenance(CanonicalCorpusAudit.Original[] originals) => (originals.Where(o => string.Equals(Attr(o.Attributes, "RECOMMENDATION"), "XML1.1", StringComparison.Ordinal) && string.Equals(Attr(o.Attributes, "VERSION"), "1.0", StringComparison.Ordinal) && string.Equals(Attr(o.Attributes, "EDITION"), "1 2 3 4", StringComparison.Ordinal)).Select(o => o.Id).Order(StringComparer.Ordinal)).ToArray().ShouldBe((new[] { "rmt-014", "rmt-016", "rmt-019" }).ToArray());

    internal static void CheckCatalogMembers(JsonElement[] members, HashSet<string> required)
    { var names = members.Select(m => Get(m, "Member")).ToArray(); names.Distinct(StringComparer.Ordinal).Count().ShouldBe(names.Length); required.IsSubsetOf(names).ShouldBeTrue(); }

    internal static string BindInput(JsonElement test, CanonicalCorpusAudit.Original original, IReadOnlyDictionary<string, FileIdentity> members)
    { string name = Member(original); members.TryGetValue(name, out var identity).ShouldBeTrue($"Missing original member {name}"); Expect(test, "InputSha256", identity!.Sha256); return name; }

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
        const string prefix = "xmlconf/eduni/namespaces/misc/"; member.ShouldStartWith(prefix,Shouldly.Case.Sensitive); return "xmlconf/eduni/misc/" + member[prefix.Length..];
    }

    internal static JsonElement PositiveIndex(JsonElement ordinary, JsonElement capped, CanonicalCorpusAudit.Original[] originals, JsonElement catalog, IReadOnlyDictionary<string, FileIdentity> identities, JsonElement registry, JsonElement inputs)
    {
        const string profileHash = "1c417145ea53b1e9016c35a601309d7757083c3df29cfd2436fe110cdeb32ace";
        var profile = registry.GetProperty("Profiles").EnumerateArray().Where(p => string.Equals(Get(p, "Id"), "XML10-ed4", StringComparison.Ordinal)).ShouldHaveSingleItem(); CanonicalHash(profile).ShouldBe(profileHash);
        byte[] raw = ReadBounded(Path.Combine(CorpusRepository.Root, "tools/XmlConformance/rules/fourth-positive-fixtures.json"), 1024 * 1024); Hash(raw).ShouldBe("45f0eabb2bdb6929ea09b963b187b03174c488c69188159f313af20946f572a5");
        using var pinDoc = JsonDocument.Parse(raw); var pins = pinDoc.RootElement; Expect(pins, "Schema", "stx-fourth-positive-fixture-projection-v1"); Expect(pins, "ProfileSha256", profileHash); Expect(pins, "CaseCount", 21);
        var ruleList = profile.GetProperty("Rules").EnumerateArray().ToArray(); var fixtureIds = ruleList.ToDictionary(r => (Get(r, "Kind"), Get(r, "Key")), _ => new List<string>());
        var first = Target(ordinary); var second = Target(capped); var cases = new List<Dictionary<string, object?>>();
        foreach (var pin in pins.GetProperty("Cases").EnumerateArray())
        {
            string id = Get(pin, "Id"), member = Get(pin, "Member"); var original = originals.Where(o => string.Equals(o.Id, id, StringComparison.Ordinal)).ShouldHaveSingleItem(); Expect(pin, "Attributes", original.Attributes); member.ShouldBe(Member(original));
            catalog.GetProperty("Members").EnumerateArray().Any(m => string.Equals(Get(m, "Member"), Get(pin, "Catalog"), StringComparison.Ordinal)).ShouldBeTrue(); var identity = identities[member]; Expect(pin, "Sha256", identity.Sha256); Expect(pin, "Bytes", identity.Bytes);
            var a = first.Where(c => string.Equals(Get(c, "Id"), id, StringComparison.Ordinal)).ShouldHaveSingleItem(); var b = second.Where(c => string.Equals(Get(c, "Id"), id, StringComparison.Ordinal)).ShouldHaveSingleItem(); Equal(a, b);
            foreach (var observed in new[] { a, b })
            { Expect(observed, "Attributes", original.Attributes); Expect(observed, "InputSha256", identity.Sha256); Expect(observed, "CoverageStatus", "applicable"); Expect(observed, "Status", "pass"); Expect(observed, "ExecutionStatus", "pass"); Expect(observed.GetProperty("ProductionEvaluation"), "Outcome", "accepted-to-eof"); }
            foreach (var link in pin.GetProperty("CuratedFixtureEvidence").EnumerateArray())
            {
                string key = Get(link, "Key"), name = Get(link, "Name"); var rule = ruleList.Where(r => string.Equals(Get(r, "Kind"), "production", StringComparison.Ordinal) && string.Equals(Get(r, "Key"), key, StringComparison.Ordinal)).ShouldHaveSingleItem();
                Expect(rule, "Name", name); Expect(rule, "Anchor", "NT-" + name); Expect(link, "Anchor", "NT-" + name); Expect(link, "Kind", "production"); Expect(link, "Expectation", "production-satisfied"); Expect(link, "RequiresValidation", false); Nonempty(link, "Rationale");
                fixtureIds[("production", key)].Add(id);
            }
            pin.GetProperty("Citation").GetProperty("ExactRuleKeys").EnumerateArray().ShouldBeEmpty();
            var projected = pin.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal); projected.Add("Ordinal", a.GetProperty("Ordinal")); projected.Add("OrdinaryObservation", a); projected.Add("CappedObservation", b); cases.Add(projected);
        }
        cases.Count.ShouldBe(21); fixtureIds.Values.Sum(v => v.Count).ShouldBe(132); fixtureIds.Values.Count(v => v.Count > 0).ShouldBe(72);
        var ordinals = cases.Select(c => ((JsonElement)c["Ordinal"]!).GetInt32()).ToArray(); ordinals.ShouldBe(ordinals.Order());
        var rules = ruleList.Select(r => { var value = r.EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal); value.Add("CuratedFixtureIds", fixtureIds[(Get(r, "Kind"), Get(r, "Key"))]); return value; }).ToArray();
        return JsonSerializer.SerializeToElement(new { SchemaVersion = 1, Claim = "Finite reviewed fixture relevance and supplied bounded observations; not exact original citation attribution, isolated rule proof, validity or conformance.", Inputs = inputs,
            ProcessingAxes = new { Ordinary = ordinary.GetProperty("ProcessingAxes"), Capped = capped.GetProperty("ProcessingAxes") }, ProductionPolicy = ordinary.GetProperty("ProductionPolicy"), EngineIdentity = ordinary.GetProperty("EngineIdentity"), HistoricalEditionAdjudication = ordinary.GetProperty("HistoricalEditionAdjudication"),
            Profiles = new[] { new { Id = "XML10-ed4", RecommendationUri = Get(profile, "RecommendationUri"), SourceSha256 = Get(profile, "SourceSha256"), Rules = rules, Cases = cases } } });
        static JsonElement[] Target(JsonElement report) => report.GetProperty("Rows").EnumerateArray().Where(r => string.Equals(Get(r.GetProperty("Profile"), "Id"), "XML10-ed4", StringComparison.Ordinal)).ShouldHaveSingleItem().GetProperty("Results").EnumerateArray().ToArray();
    }
}
