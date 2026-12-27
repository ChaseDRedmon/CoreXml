using System.Text.Json;
using XmlConformance;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Both equivalences are comparisons of bounded observations, never acceptance.
internal static class ProductionTransportAudit
{
    private const string ManifestHash = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    private static readonly string[] FieldsToCompare = ["Status", "ExecutionStatus", "CoverageStatus", "CoverageReason", "Reason"];
    private static readonly string[] IdentityFields = ["Ordinal", "Id", "Attributes", "InputSha256"];
    internal sealed record Binding(string Profile, int Ordinal, string Id, string Sha256);
    internal sealed record Bound(Dictionary<string, int> Counts, Dictionary<string, int> BoundProfiles, HashSet<Binding> Inputs, bool ArchiveBound = true);

    internal static Bound Validate(JsonElement report, bool shortRead, bool candidate, CanonicalCorpusAudit.Original[] originals, JsonElement catalog, JsonElement overlay, MatrixArchiveVerification archive, bool live = true, bool structured = true) =>
        ValidateCore(report, shortRead, candidate, live, structured, originals, catalog, overlay, archive);

    internal static Bound ValidateMetadata(JsonElement report, bool shortRead, bool candidate, bool live = true) =>
        ValidateCore(report, shortRead, candidate, live, false, null, default, default, null);

    private static Bound ValidateCore(JsonElement report, bool shortRead, bool candidate, bool live, bool structured, CanonicalCorpusAudit.Original[]? originals, JsonElement catalog, JsonElement overlay, MatrixArchiveVerification? archive)
    {
        (!structured || archive is not null).ShouldBeTrue();
        string? exceptionType = CheckPolicy(report, shortRead, candidate, live, structured);
        bool checkEvaluation = structured || exceptionType is not null && report.TryGetProperty("ProductionStructuredOutcomes", out var optIn) && optIn.ValueKind == JsonValueKind.True;
        Expect(report, "ManifestSha256", ManifestHash);
        var suppliedOverlay = report.GetProperty("AppliedOverlay");
        if (archive is not null) Equal(overlay, suppliedOverlay);
        if (suppliedOverlay.ValueKind != JsonValueKind.Null)
        {
            var correction = suppliedOverlay.GetProperty("Correction"); Expect(correction, "ManifestSha256", ManifestHash); Expect(correction, "FromBaseUri", "eduni/namespaces/misc/"); Expect(correction, "ToBaseUri", "eduni/misc/"); string.IsNullOrWhiteSpace(Get(correction, "Reason")).ShouldBeFalse();
            Expect(suppliedOverlay, "CaseIds", Enumerable.Range(1, 6).Select(i => $"hst-bh-{i:000}").Concat(Enumerable.Range(7, 3).Select(i => $"hst-lhs-{i:000}")).ToArray());
        }
        var baseline = report.GetProperty("Baseline"); Expect(baseline, "ExpectedCases", 2585); Expect(baseline, "ActualCases", 2585); Expect(baseline, "CountMatches", true); Expect(baseline, "IdentityVerified", false); Null(baseline, "HistoricalIdentity", "TransitionLedger");
        var provenance = report.GetProperty("Provenance"); Expect(provenance, "ArchiveSha256", CanonicalCorpusAudit.ArchiveHash); Expect(provenance, "MatchesPinnedArchive", true); Expect(provenance, "SelectedSnapshotVerified", true); Expect(provenance, "ExtractedCorpusVerified", false);
        var snapshot = provenance.GetProperty("SelectedSnapshot"); Expect(snapshot, "Verified", true); Expect(snapshot, "ArchiveMemberPrefix", "xmlconf/"); Expect(snapshot, "OverlayControlExcluded", true); Expect(snapshot, "ArchiveLimit", 67108864); Expect(snapshot, "MemberLimit", 100000); Expect(snapshot, "ExpandedLimit", 268435456); if (archive is not null) Expect(snapshot, "ArchiveMembers", 3697);
        var members = new Dictionary<string, FourthMatrixAudit.FileIdentity>(StringComparer.Ordinal);
        foreach (var member in snapshot.GetProperty("Members").EnumerateArray())
        {
            string name = Get(member, "Member"); name.ShouldStartWith("xmlconf/",Shouldly.Case.Sensitive); name.ShouldNotContain('\\'); name.Split('/').ShouldAllMatch(part => (part is not ("" or "." or "..")).ShouldBeTrue());
            int length = member.GetProperty("Bytes").GetInt32(); string sha = Get(member, "Sha256"); length.ShouldBeInRange(0,4194304); sha.ShouldMatch("^[0-9a-f]{64}$");
            var identity = new FourthMatrixAudit.FileIdentity(name, length, sha);
            if (archive is not null)
            {
                var entry = archive.GetFile(name); entry.Length.ShouldBe(length); using var stream = entry.Open(); byte[] data = new byte[length]; stream.ReadExactly(data); stream.ReadByte().ShouldBe(-1); Hash(data).ShouldBe(sha);
            }
            members.TryAdd(name, identity).ShouldBeTrue();
        }
        members.Count.ShouldBeInRange(1,10000); (members.Keys).ToArray().ShouldBe((members.Keys.Order(StringComparer.Ordinal)).ToArray()); Expect(snapshot, "Files", members.Count); Expect(snapshot, "Bytes", members.Values.Sum(m => (long)m.Bytes)); snapshot.GetProperty("ArchiveMembers").GetInt32().ShouldBeInRange(members.Count,100000);
        report.GetProperty("SnapshotBytes").GetInt64().ShouldBeInRange(snapshot.GetProperty("Bytes").GetInt64(),67108864);
        var consumed = archive is null ? new HashSet<string>(StringComparer.Ordinal) : catalog.GetProperty("Members").EnumerateArray().Select(m => Get(m, "Member")).ToHashSet(StringComparer.Ordinal); consumed.IsSubsetOf(members.Keys).ShouldBeTrue();
        var claimedHashes = members.Values.Select(m => m.Sha256).ToHashSet(StringComparer.Ordinal);
        string selection = Get(report, "BehaviorSelection"); var selected = report.GetProperty("SelectedCases").EnumerateArray().Select(c => c.GetString()!).ToArray(); selected.ShouldAllMatch(s => s.ShouldNotBeNull());
        if (string.Equals(selection, "all-applicable", StringComparison.Ordinal)) selected.ShouldBeEmpty(); else { selection.ShouldBe("selected-ids"); selected.Length.ShouldBeInRange(1,32); (selected).ToArray().ShouldBe((selected.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)).ToArray()); }
        var rows = report.GetProperty("Rows").EnumerateArray().ToArray(); (rows.Select(x => Get(x.GetProperty("Profile"), "Id"))).ToArray().ShouldBe((Profiles).ToArray()); if (originals is not null) originals.Length.ShouldBe(2585);
        var executions = new HashSet<int>(); var cached = new Dictionary<int, JsonElement>(); var all = new List<JsonElement>(); var bound = new Dictionary<string, int>(StringComparer.Ordinal); var inputs = new HashSet<Binding>();
        for (int p = 0; p < rows.Length; p++)
        {
            var row = rows[p]; string id = Profiles[p]; CheckProfile(row.GetProperty("Profile"), id, Recommendations[p]); bool target = id is "XML10-ed5" or "NS10-ed3";
            var cases = row.GetProperty("Results").EnumerateArray().ToArray(); cases.Length.ShouldBe(2585); Expect(row, "Total", cases.Length); int boundCount = 0;
            var ids = cases.Select(c => Get(c, "Id")).ToHashSet(StringComparer.Ordinal); ids.Count.ShouldBe(cases.Length); selected.ShouldAllMatch(s => ids.ShouldContain(s, StringComparer.Ordinal));
            if (suppliedOverlay.ValueKind != JsonValueKind.Null) suppliedOverlay.GetProperty("CaseIds").EnumerateArray().ShouldAllMatch(c => ids.ShouldContain(c.GetString()!, StringComparer.Ordinal));
            if (originals is null) CanonicalHash(JsonSerializer.SerializeToElement(cases.Select(c => new[] { c.GetProperty("Id"), c.GetProperty("Attributes") }).ToArray())).ShouldBe("453325fe5af7eb5bc53498a75b1c7d77655cf22bccfd2455196f73ecbd7fdf77");
            for (int i = 0; i < cases.Length; i++)
            {
                var test = cases[i]; Expect(test, "Ordinal", i + 1); Null(test, "OriginalCoverageStatus", "OriginalCoverageReason");
                if (originals is not null) { Expect(test, "Id", originals[i].Id); Expect(test, "Attributes", originals[i].Attributes); }
                CheckCaseStatus(test, id); if (checkEvaluation) ValidateEvaluation(test, exceptionType);
                if (test.GetProperty("InputSha256").ValueKind != JsonValueKind.Null)
                {
                    string testId = Get(test, "Id"), sha = Get(test, "InputSha256"); (target && (selected.Length == 0 || selected.Contains(testId))).ShouldBeTrue(); claimedHashes.ShouldContain(sha, StringComparer.Ordinal); executions.Add(i + 1);
                    if (originals is not null)
                    {
                        string member = FourthMatrixAudit.Member(originals[i]); members.TryGetValue(member, out var file).ShouldBeTrue($"Missing original member {member}"); Expect(test, "InputSha256", file!.Sha256);
                        consumed.Add(member); boundCount++; inputs.Add(new(id, i + 1, testId, file.Sha256)).ShouldBeTrue();
                    }
                    if (checkEvaluation)
                    {
                        var observation = JsonSerializer.SerializeToElement(new[] { test.GetProperty("InputSha256"), test.GetProperty("Status"), test.GetProperty("Reason"), test.GetProperty("ProductionEvaluation") });
                        if (!cached.TryAdd(i + 1, observation)) Equal(cached[i + 1], observation);
                    }
                }
            }
            if (target && archive is not null) bound.Add(id, boundCount);
            Equal(JsonSerializer.SerializeToElement(Counts(cases)), row.GetProperty("Counts")); ValidateSummary(row.GetProperty("ReportAcceptance"), cases); all.AddRange(cases);
        }
        executions.ShouldNotBeEmpty(); if (archive is not null) consumed.SetEquals(members.Keys).ShouldBeTrue(); Expect(report, "Executions", executions.Count); Expect(report, "ReservedWork", (long)executions.Count * 16777216); ValidateSummary(report.GetProperty("ReportAcceptance"), all);
        return new(Counts(all), bound, inputs, archive is not null);
    }

    private static Dictionary<string, int> Counts(IEnumerable<JsonElement> rows) => rows.GroupBy(r => Get(r, "Status"), StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);

    internal static string? CheckPolicy(JsonElement report, bool shortRead, bool candidate, bool live = true, bool structured = true, bool index = false)
    {
        Expect(report, "Mode", "edition-matrix"); Expect(report, "Engine", "production"); if (structured) Expect(report, "ProductionStructuredOutcomes", true);
        report.TryGetProperty("ProductionDecodedPolicy", out _).ShouldBeFalse(); if (!index) report.TryGetProperty("ProductionEventPolicy", out _).ShouldBeFalse();
        bool marked = ReaderRoutingAudit.Matrix(report, candidate ? "owned" : "historical", live) is not null; string runtime = Get(report, "Runtime"); string.IsNullOrEmpty(runtime).ShouldBeFalse();
        var identity = report.GetProperty("EngineIdentity");
        if (!marked)
        {
            Expect(identity, "Engine", "production"); Expect(identity, "VerifiedSourceBinaryProvenance", false); Expect(identity.GetProperty("BuildAssertion"), "Status", "unverified-build-assertion");
            var actualRuntime = identity.GetProperty("Runtime"); Expect(actualRuntime, "Framework", runtime); actualRuntime.EnumerateObject().ShouldAllMatch(p => string.IsNullOrEmpty(p.Value.GetString()).ShouldBeFalse());
            var components = identity.GetProperty("Components").EnumerateArray().Prepend(identity.GetProperty("Tool")).ToArray();
            (components.Select(c => Get(c, "Role"))).ToArray().ShouldBe((candidate ? new[] { "XmlConformance", "production-public-candidate-reader", "System.Xml-support-not-production-parser" } : new[] { "XmlConformance", "production-secure-wrapper", "System.Xml-parser" }).ToArray());
            foreach (var component in components) { Get(component, "Sha256").ShouldMatch("^[0-9a-f]{64}$"); Expect(component, "HashStatus", "observed-on-disk-file-not-verified-loaded-image"); Nonempty(component, "Name", "AssemblyVersion", "InformationalVersion", "FileVersion", "SourceRevisionBuildAssertion"); }
        }
        string? exceptionType = null; if (identity.TryGetProperty("OwnedExceptionType", out _)) { Expect(identity, "OwnedExceptionType", "CoreXml.XmlProcessingException"); exceptionType = candidate ? "CoreXml.XmlProcessingException" : "System.Xml.XmlException"; }
        report.TryGetProperty("ProductionPolicy", out _).ShouldBe(candidate);
        if (candidate)
        {
            var policy = JsonSerializer.SerializeToElement(new { Reader = "XmlSerializerOptions.CreateReader(Stream)", AllowDtd = true, Parser = "Core candidate behind public production facade; not System.Xml byte parser", Encoding = "strict-utf8-utf16-bom-and-declaration", Dtd = "bounded-internal-only", ExternalResolution = "denied", UnresolvedValues = "denied", EntityDepthLimit = 64, ContentModelDepthLimit = 64, BufferSize = 4096, CompleteProfile = false }).EnumerateObject().ToDictionary(p => p.Name, p => (object?)p.Value, StringComparer.Ordinal);
            if (marked) policy.Add("ReaderBackend", "owned-core-reader"); else policy.Add("UseNativeReader", false);
            Expect(report, "ProductionPolicy", policy);
        }
        string transport = candidate ? (shortRead ? "Public candidate original-byte nonseekable Stream (maximum 3 bytes/read); strict UTF8/UTF16" : "Public candidate original-byte Stream; strict UTF8/UTF16") : (shortRead ? "Original-byte nonseekable Stream (maximum 3 bytes/read)" : "Stream");
        Expect(report, "Transport", transport);
        string axis = candidate ? (shortRead ? "public-candidate-original-byte-nonseekable-stream-max-3-bytes-per-read-strict-utf8-utf16" : "public-candidate-original-byte-stream-strict-utf8-utf16") : (shortRead ? "original-byte-nonseekable-stream-max-3-bytes-per-read-bom-and-declaration" : "original-byte-stream-bom-and-declaration");
        Expect(report, "ProcessingAxes", new { Xml = "XML10-ed5", Namespaces = "NS10-ed3", PairingAuthority = "harness-choice-not-w3c-required", NamespaceProcessing = "aware", NamespaceDisabled = "not-implemented", Validation = "nonvalidating", Validating = "not-implemented", Dtd = candidate ? "bounded-internal-public-candidate" : "internal-allowed", ExternalResolution = "denied", Source = "retained-local-snapshot-bytes", Transport = axis,
            SourceByteLimit = 4194304, DocumentCharacterLimit = 16777216, OutputCharacterLimit = (int?)null, ElementDepthLimit = 1024, EntityCharacterLimit = 1048576, EntityDepthLimit = candidate ? 64 : (int?)null, ContentModelDepthLimit = candidate ? 64 : (int?)null, CompleteProfile = false });
        Null(report, "DecodedPolicy", "OptionalEncodingProbe", "InternalDtdValidityProbe", "HistoricalEditionAdjudication");
        foreach (var (key, value) in new (string, long)[] { ("CaseCharacters", 16777216), ("ExecutionLimit", 10000), ("WorkLimit", 167772160000), ("FileLimit", 4194304), ("TotalLimit", 67108864), ("AttributeLimit", 1048576), ("ReportLimit", 67108864) }) Expect(report, key, value);
        return exceptionType;
    }

    internal static void CheckProfile(JsonElement profile, string id, string date)
    {
        bool supported = id is "XML10-ed5" or "NS10-ed3", xml11 = id.Contains("11", StringComparison.Ordinal), ns = id.StartsWith("NS", StringComparison.Ordinal);
        Expect(profile, "Id", id); Expect(profile, "RecommendationUri", "https://www.w3.org/TR/" + date); Expect(profile, "Status", xml11 ? "unsupported" : "unverified");
        Expect(profile, "Availability", supported ? "supported-processing-combination" : xml11 ? "unsupported-deferred" : "historical-no-selectable-mode");
        Expect(profile, "CompleteConformance", "unverified"); Expect(profile, "HistoricalBinarySupport", "unverified"); Expect(profile, "RecommendationFamily", ns ? "namespaces" : "xml"); Expect(profile, "Version", xml11 ? "1.1" : "1.0"); Expect(profile, "Edition", id[^1..]); Expect(profile, "PairingAuthority", "harness-choice-not-w3c-required");
        Expect(profile, "ExecutionPolicy", supported ? "explicit-selection-and-legacy-policy-only" : "inventory-only"); Expect(profile, "ProcessingCombination", supported ? "XML10-ed5/NS10-ed3" : null); Nonempty(profile, "AvailabilityReason");
        string[] references = id switch { "NS10-ed1" => ["XML10-ed1"], "NS10-ed2" => ["XML10-ed4"], "NS10-ed3" => ["XML1.0-edition-unspecified"], "NS11-ed1" => ["XML10-ed3", "XML11-ed1"], "NS11-ed2" => ["XML10-ed4", "XML11-ed2"], _ => [] }; Expect(profile, "NormativeXmlReferences", references);
    }

    internal static void CheckCaseStatus(JsonElement test, string profile)
    {
        string coverage = Get(test, "CoverageStatus");
        (new[] { "applicable", "policy-excluded", "not-applicable", "optional", "unresolved", "harness-error" }).Contains(coverage, StringComparer.Ordinal).ShouldBeTrue();
        foreach (string field in FieldsToCompare) { test.GetProperty(field).ValueKind.ShouldBe(JsonValueKind.String); Get(test, field).Length.ShouldBeInRange(0,65536); }
        CheckStatus(test, profile);
    }

    internal static void CheckStatus(JsonElement test, string profile)
    {
        string status = Get(test, "Status"); bool attempted = test.GetProperty("InputSha256").ValueKind != JsonValueKind.Null;
        (new[] { "applicable", "not-evaluated", "pass", "fail", "policy-excluded", "not-applicable", "optional", "unverified", "unresolved", "harness-error", "not-run" }).Contains(status, StringComparer.Ordinal).ShouldBeTrue();
        if (status is "pass" or "fail") attempted.ShouldBeTrue();
        bool inventory = status is "applicable" or "not-evaluated"; if (inventory) attempted.ShouldBeFalse();
        if (attempted) { (new[] { "pass", "fail", "policy-excluded", "unverified", "harness-error" }).Contains(status, StringComparer.Ordinal).ShouldBeTrue(); Get(test, "InputSha256").ShouldMatch("^[0-9a-f]{64}$"); }
        if (attempted || inventory)
        {
            Expect(test, "CoverageStatus", "applicable"); var attrs = test.GetProperty("Attributes"); string recommendation = attrs.TryGetProperty("RECOMMENDATION", out var value) ? value.GetString()! : "XML1.0";
            recommendation.StartsWith("NS", StringComparison.Ordinal).ShouldBe(profile.StartsWith("NS", StringComparison.Ordinal));
        }
        Expect(test, "ExecutionStatus", !attempted ? "not-run" : status switch { "pass" => "pass", "fail" => "mismatch", "policy-excluded" => "policy-excluded", _ => "indeterminate" });
    }

    internal static void ValidateEvaluation(JsonElement test, string? exceptionType)
    {
        var evidence = test.GetProperty("ProductionEvaluation");
        if (test.GetProperty("InputSha256").ValueKind == JsonValueKind.Null || string.Equals(Get(test, "ExecutionStatus"), "indeterminate", StringComparison.Ordinal)) { evidence.ValueKind.ShouldBe(JsonValueKind.Null); return; }
        (new[] { "accepted-to-eof", "rejected", "policy-excluded" }).Contains(Get(evidence, "Outcome"), StringComparer.Ordinal).ShouldBeTrue();
        FourthMatrixAudit.ValidateOutcome(test, exceptionType);
        if (!string.Equals(Get(evidence, "Outcome"), "accepted-to-eof", StringComparison.Ordinal)) { Get(evidence, "ExceptionType").Length.ShouldBeInRange(1,65536); if (evidence.GetProperty("SourceUri").ValueKind == JsonValueKind.String) Get(evidence, "SourceUri").Length.ShouldBeInRange(0,65536); }
    }

    internal static void ValidateSummary(JsonElement summary, IReadOnlyCollection<JsonElement> cases)
    {
        int attempted = cases.Count(c => c.GetProperty("InputSha256").ValueKind != JsonValueKind.Null), mismatches = cases.Count(c => string.Equals(Get(c, "ExecutionStatus"), "mismatch", StringComparison.Ordinal)), errors = cases.Count(HarnessFailure);
        Expect(summary, "Total", cases.Count); Expect(summary, "Attempted", attempted); Expect(summary, "Mismatch", mismatches);
        Expect(summary, "Unverified", cases.Count(c => Get(c, "Status") is "unverified" or "unresolved" || string.Equals(Get(c, "ExecutionStatus"), "indeterminate", StringComparison.Ordinal))); Expect(summary, "Excluded", cases.Count(c => string.Equals(Get(c, "Status"), "policy-excluded", StringComparison.Ordinal))); Expect(summary, "NotRun", cases.Count(c => string.Equals(Get(c, "ExecutionStatus"), "not-run", StringComparison.Ordinal))); Expect(summary, "HarnessErrors", errors); Expect(summary, "CountsOverlap", true); Expect(summary, "Completeness", "unverified"); Expect(summary, "CompleteProfile", false); Expect(summary, "ExitCodeIsAcceptance", false); Expect(summary, "CountUnit", "recommendation-row-observations-may-share-execution"); Expect(summary, "Acceptance", errors != 0 || mismatches != 0 ? "mismatch-or-harness-error" : attempted == 0 ? "not-run" : "bounded-observations-only");
    }
    private static bool HarnessFailure(JsonElement row) => string.Equals(Get(row, "Status"), "harness-error", StringComparison.Ordinal) || string.Equals(Get(row, "CoverageStatus"), "harness-error", StringComparison.Ordinal);

    internal static JsonElement Compare(JsonElement ordinary, JsonElement capped, Bound first, Bound second, bool structured)
    {
        second.ArchiveBound.ShouldBe(first.ArchiveBound); (!structured || first.ArchiveBound).ShouldBeTrue("Status-location requires archive authentication");
        if (structured) { Expect(ordinary, "ProductionStructuredOutcomes", true); Expect(capped, "ProductionStructuredOutcomes", true); }
        foreach (string key in new[] { "RoutingContract", "EngineLabelSemantics" })
        { bool a = ordinary.TryGetProperty(key, out var left), b = capped.TryGetProperty(key, out var right); b.ShouldBe(a); if (a) Equal(left, right); }
        foreach (string key in new[] { "EngineIdentity", "Runtime", "ManifestSha256", "AppliedOverlay", "Provenance", "Baseline", "BehaviorSelection", "SelectedCases", "SnapshotBytes", "Executions", "ReservedWork" }) Equal(ordinary.GetProperty(key), capped.GetProperty(key));
        capped.TryGetProperty("ProductionPolicy", out var otherPolicy).ShouldBe(ordinary.TryGetProperty("ProductionPolicy", out var policy)); if (policy.ValueKind != JsonValueKind.Undefined) Equal(policy, otherPolicy);
        Equal(JsonSerializer.SerializeToElement(first.BoundProfiles), JsonSerializer.SerializeToElement(second.BoundProfiles)); first.Inputs.SetEquals(second.Inputs).ShouldBeTrue();
        var differences = new List<object>(); var rawReasons = new List<object>(); int attempted = 0, equalMismatches = 0; var agreements = new Dictionary<string, int>(StringComparer.Ordinal) { ["accepted-to-eof"] = 0, ["rejected"] = 0, ["policy-excluded"] = 0 };
        var rows = ordinary.GetProperty("Rows").EnumerateArray().ToArray(); var otherRows = capped.GetProperty("Rows").EnumerateArray().ToArray(); otherRows.Length.ShouldBe(rows.Length);
        foreach (var (row, otherRow) in rows.Zip(otherRows))
        {
            var profile = row.GetProperty("Profile"); Equal(profile, otherRow.GetProperty("Profile")); string id = Get(profile, "Id");
            var cases = row.GetProperty("Results").EnumerateArray().ToArray(); var others = otherRow.GetProperty("Results").EnumerateArray().ToArray(); others.Length.ShouldBe(cases.Length);
            foreach (var (a, b) in cases.Zip(others))
            {
                foreach (string field in IdentityFields) Equal(a.GetProperty(field), b.GetProperty(field)); int ordinal = a.GetProperty("Ordinal").GetInt32(); string testId = Get(a, "Id");
                var changed = new Dictionary<string, object>(StringComparer.Ordinal); foreach (string field in FieldsToCompare) if (!Equivalent(a.GetProperty(field), b.GetProperty(field))) changed.Add(field, new { Ordinary = a.GetProperty(field), ShortRead = b.GetProperty(field) });
                if (structured)
                {
                    if (!string.Equals(Get(a, "Reason"), Get(b, "Reason"), StringComparison.Ordinal)) rawReasons.Add(new { Profile = id, Ordinal = ordinal, Id = testId, Ordinary = Get(a, "Reason"), ShortRead = Get(b, "Reason") });
                    var p = a.GetProperty("ProductionEvaluation"); var q = b.GetProperty("ProductionEvaluation"); if (!Equivalent(p, q)) changed.Add("ProductionEvaluation", new { Ordinary = p, ShortRead = q });
                    bool harness = HarnessFailure(a) || HarnessFailure(b);
                    if (a.GetProperty("InputSha256").ValueKind != JsonValueKind.Null)
                    {
                        attempted++;
                        // Validate already bound both reports to the same named
                        // original and checked supported target/selection. Null URI
                        // is an actual parser observation, never manufactured.
                        bool bound = first.Inputs.Contains(new(id, ordinal, testId, Get(a, "InputSha256"))); bool located = Located(p, bound) && Located(q, bound);
                        if (!bound || !located || harness) changed["InsufficientEvidence"] = "Harness/indeterminate outcome, unbound input or rejection without known positive coordinates and an admissible actual SourceUri.";
                        else if (!string.Equals(Get(p, "Outcome"), "policy-excluded", StringComparison.Ordinal) && !string.Equals(Get(q, "Outcome"), "policy-excluded", StringComparison.Ordinal)) changed.Remove("Reason");
                        if (changed.Count == 0) { agreements[Get(p, "Outcome")]++; if (string.Equals(Get(a, "Status"), "fail", StringComparison.Ordinal)) equalMismatches++; }
                    }
                    else if (harness) changed["InsufficientEvidence"] = "Harness failure without an executed observation.";
                }
                if (changed.Count != 0) differences.Add(new { Profile = id, Ordinal = ordinal, Id = testId, Fields = changed });
            }
        }
        var result = new Dictionary<string, object?>(StringComparer.Ordinal)
        { ["SchemaVersion"] = structured ? 2 : 1, ["Claim"] = structured ? "Agreement is not pass, acceptance, conformance or milestone closure. The pinned archive authenticates inputs, not reported outcomes, source revision or loaded images." : "Agreement is not pass, acceptance, conformance or milestone closure. Input provenance is asserted; on-disk hashes do not authenticate source revision or loaded images.",
            ["Agreement"] = differences.Count == 0, ["ObservationCount"] = 12 * 2585, ["DifferenceCount"] = differences.Count, ["OrdinaryCounts"] = first.Counts, ["ShortReadCounts"] = second.Counts, ["Differences"] = differences };
        if (first.ArchiveBound) result["ArchiveBinding"] = new { ArchiveSha256 = CanonicalCorpusAudit.ArchiveHash, BoundProfiles = first.BoundProfiles };
        if (structured) { result["Equivalence"] = "status-location"; result["ExecutedObservationCount"] = attempted; result["NotExecutedObservationCount"] = 12 * 2585 - attempted; result["OutcomeAgreementCounts"] = agreements; result["EqualExpectationMismatchCount"] = equalMismatches; result["RawReasonDifferenceCount"] = rawReasons.Count; result["RawReasonDifferences"] = rawReasons; }
        return JsonSerializer.SerializeToElement(result);
        static bool Located(JsonElement value, bool bound) => value.ValueKind != JsonValueKind.Null && (!string.Equals(Get(value, "Outcome"), "rejected", StringComparison.Ordinal) || (value.GetProperty("LineNumber").ValueKind == JsonValueKind.Number && value.GetProperty("LineNumber").GetInt32() > 0 && value.GetProperty("LinePosition").ValueKind == JsonValueKind.Number && value.GetProperty("LinePosition").GetInt32() > 0 && (value.GetProperty("SourceUri").ValueKind == JsonValueKind.String || value.GetProperty("SourceUri").ValueKind == JsonValueKind.Null && bound)));
    }
}
