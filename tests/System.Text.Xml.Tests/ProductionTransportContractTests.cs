using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;
using Xunit.Sdk;
using XmlConformance;
using static SystemTextXml.Tests.CorpusEditionAuditTests;
using static SystemTextXml.Tests.ProductionDtdCorpusAudit;
using static SystemTextXml.Tests.ProductionTransportAudit;

namespace SystemTextXml.Tests;

// Former comparator metadata tests. The isolated rows below are claims only,
// not authenticated original bytes, execution, or a runtime comparison report.
public sealed class ProductionTransportContractTests
{
    private const string Digest = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string OtherDigest = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Target = "XML10-ed5";

    [Fact, Trait("Category", "Corpus")]
    public void Transport_status_and_structured_outcome_claims_are_independently_checked()
    {
        foreach (string status in new[] { "applicable", "not-evaluated" }) CheckCaseStatus(Element(Case(status, null)), "XML10-ed1");
        foreach (string? digest in new string?[] { null, Digest }) CheckCaseStatus(Element(Case("harness-error", digest)), Target);
        foreach (string status in new[] { "pass", "fail", "policy-excluded", "unverified" }) CheckCaseStatus(Element(Case(status)), Target);
        foreach (string status in new[] { "applicable", "not-evaluated" }) Reject(() => CheckCaseStatus(Element(Case(status)), Target));
        foreach (string status in new[] { "pass", "fail" }) Reject(() => CheckCaseStatus(Element(Case(status, null)), Target));
        Reject(() => CheckCaseStatus(Element(Case("pass", recommendation: "NS1.0")), Target));
        Reject(() => CheckCaseStatus(Element(Case("applicable", null, coverage: "not-applicable")), Target));
        Reject(() => CheckCaseStatus(Element(Case("harness-error", coverage: "harness-error")), Target));
        var invalid = Case("not-evaluated", null); invalid["ExecutionStatus"] = "pass"; Reject(() => CheckCaseStatus(Element(invalid), Target));
        foreach (var (outcome, kind, status) in new[] { ("accepted-to-eof", "valid", "pass"), ("accepted-to-eof", "not-wf", "fail"), ("rejected", "valid", "fail"), ("rejected", "not-wf", "pass"), ("policy-excluded", "valid", "policy-excluded") })
        {
            var row = Case(status, kind: kind, outcome: outcome); ValidateEvaluation(Element(row), null);
            var changed = row.DeepClone(); changed["Status"] = string.Equals(status, "fail", StringComparison.Ordinal) ? "pass" : "fail"; changed["ExecutionStatus"] = string.Equals(status, "fail", StringComparison.Ordinal) ? "pass" : "mismatch";
            Reject(() => ValidateEvaluation(Element(changed), null));
        }
        var policy = Case("policy-excluded", outcome: "policy-excluded"); policy["ProductionEvaluation"]!["LineNumber"] = true; Reject(() => ValidateEvaluation(Element(policy), null));
        var absent = Case("not-run", null); ValidateEvaluation(Element(absent), null); absent["ProductionEvaluation"] = new JsonObject(); Reject(() => ValidateEvaluation(Element(absent), null));
        foreach (string type in new[] { "System.Text.Xml.XmlProcessingException", "System.Xml.XmlException" })
        {
            var row = Case("fail", outcome: "rejected", type: type); ValidateEvaluation(Element(row), type);
            string other = string.Equals(type, "System.Xml.XmlException", StringComparison.Ordinal) ? "System.Text.Xml.XmlProcessingException" : "System.Xml.XmlException";
            Refuse(row, r => r["ProductionEvaluation"]!["ExceptionType"] = other, v => ValidateEvaluation(v, type));
            foreach (string coordinate in new[] { "LineNumber", "LinePosition" })
            {
                Refuse(row, r => r["ProductionEvaluation"]![coordinate] = true, v => ValidateEvaluation(v, type));
                Refuse(row, r => r["ProductionEvaluation"]![coordinate] = null, v => ValidateEvaluation(v, type));
                Refuse(row, r => r["ProductionEvaluation"]!.AsObject().Remove(coordinate), v => ValidateEvaluation(v, type));
            }
        }
    }

    [Fact, Trait("Category", "Corpus")]
    public void Transport_comparison_metadata_preserves_raw_differences_and_refuses_insufficient_evidence()
    {
        var left = Report(Case("fail")); var right = left.DeepClone(); var unbound = BindingFor(left, false);
        var strict = Compare(Element(left), Element(right), unbound, unbound, false); Expect(strict, "Agreement", true); Expect(strict.GetProperty("OrdinaryCounts"), "fail", 1); Assert.Contains("not pass", Get(strict, "Claim"), StringComparison.Ordinal);
        Row(right)["Reason"] = "different failure"; strict = Compare(Element(left), Element(right), unbound, unbound, false); Expect(strict, "Agreement", false); Expect(strict, "DifferenceCount", 1);
        Expect(strict.GetProperty("Differences")[0].GetProperty("Fields").GetProperty("Reason"), "ShortRead", "different failure");
        Refuse(right, r => Row(r)["InputSha256"] = OtherDigest, v => Compare(Element(left), v, unbound, unbound, false));
        Reject(() => Compare(Element(left), Element(right), unbound, unbound, true));
        var bound = BindingFor(left, true);
        var location = Compare(Element(left), Element(right), bound, bound, true); Expect(location, "Agreement", true); Expect(location, "RawReasonDifferenceCount", 1); Expect(location.GetProperty("RawReasonDifferences")[0], "ShortRead", "different failure");
        Expect(location, "EqualExpectationMismatchCount", 1); Expect(location.GetProperty("OutcomeAgreementCounts"), "rejected", 1); Expect(location.GetProperty("ArchiveBinding").GetProperty("BoundProfiles"), Target, 1); Assert.Contains("not pass, acceptance", Get(location, "Claim"), StringComparison.Ordinal);
        foreach (var (field, value) in new (string, object? )[] { ("LineNumber", null), ("LinePosition", 0), ("SourceUri", null), ("SourceUri", ""), ("ExceptionType", "Other.Exception"), ("LineNumber", 4), ("LinePosition", 5) })
        {
            var changed = right.DeepClone(); Row(changed)["ProductionEvaluation"]![field] = value is null ? null : Node(value);
            var result = Compare(Element(left), Element(changed), bound, bound, true); Expect(result, "Agreement", false); Expect(result.GetProperty("OutcomeAgreementCounts"), "rejected", 0);
            Assert.True(result.GetProperty("Differences")[0].GetProperty("Fields").TryGetProperty("ProductionEvaluation", out _)); Expect(result, "RawReasonDifferenceCount", 1);
        }
        // Equal observed null URI may agree only with exact same-member input binding.
        foreach (string? uri in new string?[] { null, "file:///fixture.xml" })
        {
            left = Report(Case("fail")); right = left.DeepClone(); foreach (var report in new[] { left, right }) Row(report)["ProductionEvaluation"]!["SourceUri"] = uri;
            Row(right)["Reason"] = "short-read wording"; bound = BindingFor(left, true); Expect(Compare(Element(left), Element(right), bound, bound, true), "Agreement", true);
            var exact = Assert.Single(bound.Inputs);
            foreach (Binding? wrong in new Binding?[] { exact with { Profile = "NS10-ed3" }, exact with { Profile = "XML10-ed4" }, exact with { Ordinal = 2 }, exact with { Id = "another-original" }, exact with { Sha256 = OtherDigest }, new(Target, 2, "another-original", OtherDigest), null })
            {
                var missing = bound with { Inputs = wrong is null ? [] : [wrong] }; var result = Compare(Element(left), Element(right), missing, missing, true);
                Expect(result, "Agreement", false); Expect(result.GetProperty("OutcomeAgreementCounts"), "rejected", 0); Expect(result, "EqualExpectationMismatchCount", 0); Assert.True(result.GetProperty("Differences")[0].GetProperty("Fields").TryGetProperty("InsufficientEvidence", out _));
            }
        }
        foreach (var (line, col) in new (int?, int?)[] { (null, null), (0, 3), (2, 0) })
        {
            var a = Report(Case("fail")); var b = a.DeepClone(); foreach (var r in new[] { a, b }) { Row(r)["ProductionEvaluation"]!["LineNumber"] = line; Row(r)["ProductionEvaluation"]!["LinePosition"] = col; }
            var value = BindingFor(a, true); var result = Compare(Element(a), Element(b), value, value, true); Expect(result, "Agreement", false); Assert.True(result.GetProperty("Differences")[0].GetProperty("Fields").TryGetProperty("InsufficientEvidence", out _));
        }
        foreach (bool changeOutcome in new[] { false, true })
        {
            var a = Report(Case("fail")); var b = a.DeepClone(); Row(b)["Reason"] = "different synthetic reason";
            if (changeOutcome) Row(b)["ProductionEvaluation"] = Node(new { Outcome = "accepted-to-eof", ExceptionType = (string?)null, LineNumber = (int?)null, LinePosition = (int?)null, SourceUri = (string?)null });
            else Row(b)["ProductionEvaluation"]!["ExceptionType"] = "Other.Exception";
            var value = BindingFor(a, true); var result = Compare(Element(a), Element(b), value, value, true); Expect(result, "Agreement", false); Expect(result, "RawReasonDifferenceCount", 1);
            Assert.True(result.GetProperty("Differences")[0].GetProperty("Fields").TryGetProperty("ProductionEvaluation", out _)); Assert.All(result.GetProperty("OutcomeAgreementCounts").EnumerateObject(), p => Assert.Equal(0, p.Value.GetInt32()));
        }
        foreach (var (status, sha, outcome) in new (string, string?, string?)[] { ("policy-excluded", Digest, "policy-excluded"), ("not-run", null, null), ("harness-error", Digest, null), ("harness-error", null, null), ("unverified", Digest, null) })
        foreach (bool differentReason in new[] { false, true })
        {
            var a = Report(Case(status, sha, outcome: outcome)); var b = a.DeepClone(); if (differentReason) Row(b)["Reason"] = "different synthetic reason";
            var value = BindingFor(a, true); var result = Compare(Element(a), Element(b), value, value, true); Expect(result, "RawReasonDifferenceCount", differentReason ? 1 : 0);
            if (differentReason) { Expect(result, "Agreement", false); Assert.True(result.GetProperty("Differences")[0].GetProperty("Fields").TryGetProperty("Reason", out _)); }
            if (status is "harness-error" or "unverified") { Expect(result, "Agreement", false); Assert.True(result.GetProperty("Differences")[0].GetProperty("Fields").TryGetProperty("InsufficientEvidence", out _)); }
            Expect(result.GetProperty("OutcomeAgreementCounts"), "rejected", 0); Expect(result, "EqualExpectationMismatchCount", 0);
            if (!string.Equals(status, "policy-excluded", StringComparison.Ordinal) || differentReason) Assert.All(result.GetProperty("OutcomeAgreementCounts").EnumerateObject(), p => Assert.Equal(0, p.Value.GetInt32()));
        }
        // Cross-generation / cross-profile comparisons cannot acquire credit.
        var old = Report(Case("fail")); var marked = old.DeepClone(); marked["RoutingContract"] = "historical-native-reader-source-v1"; marked["EngineLabelSemantics"] = "fixture";
        var metadata = BindingFor(old, false); Reject(() => Compare(Element(old), Element(marked), metadata, metadata, false)); Reject(() => Compare(Element(marked), Element(old), metadata, metadata, false));
        var current = marked.DeepClone(); current["RoutingContract"] = "consolidated-core-reader-source-v2"; Reject(() => Compare(Element(marked), Element(current), metadata, metadata, false));
        var candidate = old.DeepClone(); candidate["ProductionPolicy"] = new JsonObject(); Reject(() => Compare(Element(old), Element(candidate), metadata, metadata, false));
        Reject(() => ValidateMetadata(Element(old), false, false, live: false));
    }

    // Full actual matrix metadata, not the old synthetic 31,020 invented rows.
    // The preceding actual audit validates both routes; exercise the same C#
    // validator against representative complete-schema corruptions.
    internal static void CheckFullSchema(JsonElement report, bool shortRead, bool candidate)
    {
        var original = JsonNode.Parse(report.GetRawText())!;
        void ValidateChanged(JsonElement value) => ValidateMetadata(value, shortRead, candidate, live: false);
        var verified = ValidateMetadata(report, shortRead, candidate, live: false); Assert.False(verified.ArchiveBound);
        string before = original.ToJsonString();
        // The old complete-schema negative list uses capped reports; the
        // swapped typed rejection identity must be checked on both carriers.
        if (shortRead) foreach (Action<JsonNode> mutate in new Action<JsonNode>[]
        {
            r => r["Transport"] = "decoded observer", r => r["ProductionDecodedPolicy"] = new JsonObject(),
            r => r["Rows"]!.AsArray().RemoveAt(11), r => r["Rows"]![4]!["Results"]!.AsArray().RemoveAt(0),
            r => r["Rows"]![4]!["Counts"]!["fail"] = 0, r => r["ProcessingAxes"]!["EntityDepthLimit"] = true,
            r => r["Provenance"]!["SelectedSnapshot"]!["Members"]![0]!["Member"] = "xmlconf/../bad",
            r => r["ReportAcceptance"]!["ExitCodeIsAcceptance"] = true, r => r["Executions"] = 0
        }) Refuse(original, mutate, ValidateChanged);
        int rejectIndex = original["Rows"]![4]!["Results"]!.AsArray().Select((r, i) => (r, i)).First(p => string.Equals((string?)p.r?["ProductionEvaluation"]?["Outcome"], "rejected", StringComparison.Ordinal)).i;
        Refuse(original, r => r["Rows"]![4]!["Results"]![rejectIndex]!["ProductionEvaluation"]!["LineNumber"] = true, ValidateChanged);
        string other = candidate ? "System.Xml.XmlException" : "System.Text.Xml.XmlProcessingException";
        Refuse(original, r => r["Rows"]![4]!["Results"]![rejectIndex]!["ProductionEvaluation"]!["ExceptionType"] = other, ValidateChanged);
        Assert.Equal(before, original.ToJsonString()); Equal(report, Element(original));
    }

    internal static void CheckPreflight(JsonElement ordinary, JsonElement capped, string ordinaryPath, string cappedPath, CanonicalCorpusAudit.Original[] originals, JsonElement catalog, JsonElement overlay, MatrixArchiveVerification archive, string directory)
    {
        var a = JsonNode.Parse(ordinary.GetRawText())!; var b = JsonNode.Parse(capped.GetRawText())!;
        // An authenticated hash for a different original is still invalid here.
        // Both metadata-only reports are internally consistent and agree; the
        // real archive binding must fail before any output file is created.
        var rows = a["Rows"]![4]!["Results"]!.AsArray(); var attempts = rows.Select((r, i) => (r, i)).Where(p => p.r!["InputSha256"] is not null).ToArray();
        string firstHash = (string)attempts[0].r!["InputSha256"]!; string otherHash = (string)attempts.First(p => !string.Equals((string)p.r!["InputSha256"]!, firstHash, StringComparison.Ordinal)).r!["InputSha256"]!;
        foreach (var report in new[] { a, b }) report["Rows"]![4]!["Results"]![attempts[0].i]!["InputSha256"] = otherHash;
        var left = Element(a); var right = Element(b); var x = ValidateMetadata(left, false, true); var y = ValidateMetadata(right, true, true);
        Expect(Compare(left, right, x, y, false), "Agreement", true);
        string invalidDirectory = Path.Combine(directory, "invalid-binding"); Directory.CreateDirectory(invalidDirectory);
        Assert.ThrowsAny<XunitException>(() => ProductionTransportArchiveTests.CheckPair(left, right, ordinaryPath, cappedPath, originals, catalog, overlay, archive, invalidDirectory, true, true));
        Assert.Empty(Directory.EnumerateFiles(invalidDirectory));
        string existing = Path.Combine(directory, "strict.json"); byte[] before = ReadBounded(existing, CanonicalCorpusAudit.ReportLimit); using var doc = JsonDocument.Parse(before);
        var value = doc.RootElement.EnumerateObject().Where(p => !string.Equals(p.Name, "InputReportSha256", StringComparison.Ordinal)).ToDictionary(p => p.Name, p => p.Value, StringComparer.Ordinal);
        Assert.ThrowsAny<IOException>(() => ProductionTransportArchiveTests.WriteComparison(existing, JsonSerializer.SerializeToElement(value), doc.RootElement.GetProperty("InputReportSha256")));
        Assert.Equal(before, ReadBounded(existing, CanonicalCorpusAudit.ReportLimit));
        // A complete but vacuous metadata matrix must still refuse comparison.
        var empty = JsonNode.Parse(ordinary.GetRawText())!;
        foreach (var family in empty["Rows"]!.AsArray())
        {
            var cases = family!["Results"]!.AsArray();
            foreach (var row in cases.Where(r => r!["InputSha256"] is not null))
            { row!["InputSha256"] = null; row["Status"] = "not-evaluated"; row["ExecutionStatus"] = "not-run"; row["ProductionEvaluation"] = null; }
            family["Counts"] = Node(cases.GroupBy(r => (string)r!["Status"]!, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal));
            var summary = family["ReportAcceptance"]!; summary["Attempted"] = 0; summary["Mismatch"] = 0; summary["NotRun"] = cases.Count; summary["Acceptance"] = "not-run";
            ValidateSummary(Element(summary), cases.Select(r => Element(r!)).ToArray());
        }
        empty["Executions"] = 0; empty["ReservedWork"] = 0;
        var aggregate = empty["ReportAcceptance"]!; var allCases = empty["Rows"]!.AsArray().SelectMany(f => f!["Results"]!.AsArray()).Select(r => Element(r!)).ToArray();
        aggregate["Attempted"] = 0; aggregate["Mismatch"] = 0; aggregate["NotRun"] = allCases.Length; aggregate["Acceptance"] = "not-run";
        ValidateSummary(Element(aggregate), allCases);
        Reject(() => ValidateMetadata(Element(empty), false, true));
    }

    private static JsonNode Case(string status, string? sha = Digest, string coverage = "applicable", string recommendation = "XML1.0", string kind = "valid", string? outcome = "rejected", string type = "System.Xml.XmlException") => Node(new
    {
        Ordinal = 1, Id = "control", Attributes = new { TYPE = kind, RECOMMENDATION = recommendation }, InputSha256 = sha, Status = status,
        ExecutionStatus = sha is null ? "not-run" : status switch { "pass" => "pass", "fail" => "mismatch", "policy-excluded" => "policy-excluded", _ => "indeterminate" }, CoverageStatus = coverage, CoverageReason = "control", Reason = "shared failure",
        ProductionEvaluation = sha is null || outcome is null ? null : new { Outcome = outcome, ExceptionType = string.Equals(outcome, "accepted-to-eof", StringComparison.Ordinal) ? null : type, LineNumber = string.Equals(outcome, "accepted-to-eof", StringComparison.Ordinal) ? (int?)null : 2, LinePosition = string.Equals(outcome, "accepted-to-eof", StringComparison.Ordinal) ? (int?)null : 3, SourceUri = string.Equals(outcome, "accepted-to-eof", StringComparison.Ordinal) ? null : "file:///fixture.xml" }
    });
    private static JsonNode Report(JsonNode row)
    {
        var report = new JsonObject(); foreach (string key in new[] { "EngineIdentity", "Runtime", "ManifestSha256", "AppliedOverlay", "Provenance", "Baseline", "BehaviorSelection", "SelectedCases", "SnapshotBytes", "Executions", "ReservedWork" }) report[key] = null;
        report["ProductionStructuredOutcomes"] = true; report["Rows"] = Node(new[] { new { Profile = new { Id = Target }, Results = new[] { row } } }); return report;
    }
    private static JsonNode Row(JsonNode report) => report["Rows"]![0]!["Results"]![0]!;
    private static Bound BindingFor(JsonNode report, bool archive)
    {
        var row = Row(report); string? sha = (string?)row["InputSha256"]; return new(new(StringComparer.Ordinal) { [(string)row["Status"]!] = 1 }, archive ? new(global::System.StringComparer.Ordinal) { [Target] = sha is null ? 0 : 1 } : new(global::System.StringComparer.Ordinal), archive && sha is not null ? [new(Target, 1, "control", sha)] : [], archive);
    }
    private static void Refuse(JsonNode original, Action<JsonNode> mutate, Action<JsonElement> check) { var changed = original.DeepClone(); mutate(changed); Reject(() => check(Element(changed))); }
    private static void Reject(Action action) { var error = Xunit.Record.Exception(action); Assert.True(error is XunitException or KeyNotFoundException or InvalidOperationException, error?.ToString() ?? "Unexpected acceptance"); }
    private static JsonNode Node<T>(T value) => JsonSerializer.SerializeToNode(value)!;
    private static JsonElement Element(JsonNode value) => JsonSerializer.SerializeToElement(value);
}
