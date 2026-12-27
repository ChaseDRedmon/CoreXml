using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Xml.Linq;
using XmlConformance;
using static CoreXml.Tests.CorpusEditionAuditTests;
using static CoreXml.Tests.ProductionDtdCorpusAudit;
using FrameworkReader = global::System.Xml.XmlReader;
using FrameworkSettings = global::System.Xml.XmlReaderSettings;
using NUnit.Framework;
using Shouldly;
using CoreXml.TestSupport;

namespace CoreXml.Tests;

// Independent source-oracle fingerprints: original Expat catalog mapping and
// accepted historical reference coverage, never current producer results.
internal static class CanonicalCorpusAudit
{
    internal const string ArchiveHash = "f9510b3532926e1b4c2e54855b021e4b8a66ec98a5337dcf4ff07e8a41968deb";
    internal const string BaselineHash = "0054ebf2fd13167a980611c8646d4b26a88a611d5b1d4ca0c9247d0f37953beb";
    internal const string SelectionHash = "3ab9ed015507911a0f8af59635dbfcfa3a154ed30ba562227f5f7829d295d310";
    internal const string Profile = "Experimental decoded Stream XML1.0 internal-DTD Second Canonical Form subset; finite notation identifiers, no parameter references/external IO; not certification";
    private const string ManifestHash = "a10d3fc409fc0de5ea1758d2e4fe6efcbc51df6d1942c80f299dbbe085b2fd52";
    private const string OverlayHash = "c541968b9b80dbc2619cfc2daf6bb550b0d0fecfe7e11d9db136fe25f97df53f";
    internal const int ReportLimit = 64 * 1024 * 1024;
    internal const int AggregateLimit = 256 * 1024 * 1024;

    internal sealed record Original(string Id, Dictionary<string, string> Attributes, string? InputMember, string? ExpectedMember);
    internal sealed record InventoryRow(string Id, Dictionary<string, string> Attributes, string? InputMember, string? ExpectedMember,
        bool Eligible, string[] Reasons, string Status = "not-evaluated", [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Detail = null);

    internal static (Original[] Originals, JsonElement Snapshot) BindCatalog(string manifest, MatrixArchiveVerification archive)
    {
        // Reuse the bounded local catalog reader and independently authenticate
        // all consumed catalog bytes. The separate Expat fingerprint protects
        // the attribute and original-path semantics even if the tool shares a reader.
        string root = Path.GetDirectoryName(manifest)!;
        var snapshot = new MatrixSnapshot(root);
        byte[] raw = snapshot.Read(new Uri(manifest)); Hash(raw).ShouldBe(ManifestHash);
        using var stream = new MemoryStream(raw, false);
        using var reader = FrameworkReader.Create(stream, new FrameworkSettings
        {
            DtdProcessing = global::System.Xml.DtdProcessing.Parse, XmlResolver = snapshot,
            MaxCharactersInDocument = ReportLimit, MaxCharactersFromEntities = ReportLimit
        }, manifest);
        var document = XDocument.Load(reader);
        var originals = Catalog.Validate(document).Select(test =>
        {
            var attributes = test.Attributes().ToDictionary(a => a.Name.ToString(), a => a.Value, StringComparer.Ordinal);
            // Resolve only the original catalog's virtual paths, without applying
            // the nine-case overlay; no returned report path becomes an oracle.
            Uri basis = new("file:///xmlconf/xmlconf.xml");
            foreach (var ancestor in test.AncestorsAndSelf().Reverse())
                if (ancestor.Attribute(XNamespace.Xml + "base") is { } value) basis = new Uri(basis, value.Value);
            string? Member(string key)
            {
                string? relative = attributes.GetValueOrDefault(key); if (string.IsNullOrEmpty(relative)) return null;
                var uri = new Uri(basis, relative);
                uri.AbsoluteUri.ShouldStartWith("file:///xmlconf/",Shouldly.Case.Sensitive);
                uri.Query.ShouldBeEmpty(); uri.Fragment.ShouldBeEmpty(); return uri.AbsoluteUri["file:///".Length..];
            }
            return new Original(attributes["ID"], attributes, Member("URI"), Member("OUTPUT"));
        }).ToArray();
        originals.Length.ShouldBe(2585); originals.Select(o => o.Id).Distinct(StringComparer.Ordinal).Count().ShouldBe(2585);
        CanonicalHash(JsonSerializer.SerializeToElement(originals)).ShouldBe("2f49238f844a6abb9f9c4cc96c8e2106f349e9bb4d089f2b598e04da8ec8ba4a");
        var verified = JsonSerializer.SerializeToElement(archive.Verify(root, snapshot));
        Expect(verified, "Verified", true); Expect(verified, "ArchiveMembers", 3697);
        Expect(verified, "Files", 23); Expect(verified, "Bytes", 667300);
        CanonicalHash(verified.GetProperty("Members")).ShouldBe("554e3c5351c5e6cb82c3a74358a2a9028fa9e0c39e19e9e7c42f5f19668d86f5");
        return (originals, verified);
    }

    internal static JsonElement Overlay(string path)
    {
        byte[] raw = ReadBounded(path, ReportLimit); Hash(raw).ShouldBe(OverlayHash);
        using var document = JsonDocument.Parse(raw);
        return JsonSerializer.SerializeToElement(new { Correction = document.RootElement,
            CaseIds = Enumerable.Range(1, 6).Select(i => $"hst-bh-{i:000}").Concat(Enumerable.Range(7, 3).Select(i => $"hst-lhs-{i:000}")) });
    }

    internal static string? HistoricalBaseline()
    {
        string? path = Environment.GetEnvironmentVariable("STX_XML_TEST_CANONICAL_BASELINE");
        if (string.IsNullOrEmpty(path)) return null;
        Path.IsPathFullyQualified(path).ShouldBeTrue(); Hash(ReadBounded(path, ReportLimit)).ShouldBe(BaselineHash); return path;
    }

    internal static void CheckReference(JsonElement reference, string manifest, JsonElement overlay, JsonElement snapshot, bool historicalBaseline, bool live = true)
    {
        Expect(reference, "Mode", "edition-matrix"); Expect(reference, "Manifest", manifest); Expect(reference, "ManifestSha256", ManifestHash);
        Equal(overlay, reference.GetProperty("AppliedOverlay"));
        if (ReaderRoutingAudit.Matrix(reference, "inventory", live) is not null)
        { Nonempty(reference, "Runtime"); Nonempty(reference.GetProperty("EngineIdentity").GetProperty("Runtime"), "Framework"); }
        Expect(reference, "Engine", "none-inventory-only"); Expect(reference, "Transport", "none"); Expect(reference, "BehaviorSelection", "inventory");
        Expect(reference, "SelectedCases", Array.Empty<string>()); Expect(reference, "Executions", 0);
        var axes = reference.GetProperty("ProcessingAxes"); Expect(axes, "Dtd", "not-run"); Expect(axes, "Transport", "none");
        foreach (string field in new[] { "OptionalEncodingProbe", "InternalDtdValidityProbe" }) OptionalNull(reference, field);
        var provenance = reference.GetProperty("Provenance"); Expect(provenance, "SelectedSnapshotVerified", true); Expect(provenance, "ArchiveSha256", ArchiveHash);
        Equal(snapshot, provenance.GetProperty("SelectedSnapshot")); Expect(provenance, "ExtractedCorpusVerified", false);
        var baseline = reference.GetProperty("Baseline"); Expect(baseline, "IdentityVerified", historicalBaseline);
        if (historicalBaseline) Expect(baseline.GetProperty("HistoricalIdentity"), "ReportSha256", BaselineHash);
        else Null(baseline, "HistoricalIdentity", "TransitionLedger");
        foreach (var matrix in reference.GetProperty("Rows").EnumerateArray())
        foreach (var row in matrix.GetProperty("Results").EnumerateArray())
        {
            Null(row, "InputSha256"); Expect(row, "ExecutionStatus", "not-run"); OptionalNull(row, "ProductionEvaluation"); OptionalNull(row, "EventEvaluation");
        }
    }

    private static void OptionalNull(JsonElement value, string key)
    { if (value.TryGetProperty(key, out var field)) field.ValueKind.ShouldBe(JsonValueKind.Null); }

    internal static InventoryRow[] CheckReferenceAndSelect(JsonElement reference, string manifest, JsonElement overlay, JsonElement snapshot,
        Original[] originals, bool historicalBaseline, bool live = true, Func<JsonElement, Original[], InventoryRow[]>? select = null)
    {
        CheckReference(reference, manifest, overlay, snapshot, historicalBaseline, live);
        return (select ?? Select)(reference, originals);
    }

    internal static InventoryRow[] Select(JsonElement reference, Original[] originals)
    {
        var matrices = reference.GetProperty("Rows").EnumerateArray().ToArray();
        (matrices.Select(m => Get(m.GetProperty("Profile"), "Id"))).ToArray().ShouldBe((Profiles).ToArray());
        matrices.ShouldAllMatch(m => m.GetProperty("Results").GetArrayLength().ShouldBe(2585));
        var coverage = matrices.Select(m => new { Profile = Get(m.GetProperty("Profile"), "Id"), Results = m.GetProperty("Results").EnumerateArray().Select(r => new { Id = Get(r, "Id"), CoverageStatus = Get(r, "CoverageStatus"), CoverageReason = Get(r, "CoverageReason") }) });
        CanonicalHash(JsonSerializer.SerializeToElement(coverage)).ShouldBe("f34a38d3ce7f272549c063059f17174be9bd420a67306b52a8e7e33558c2c9f6");
        var matrix = matrices.Where(m => string.Equals(Get(m.GetProperty("Profile"), "Id"), "XML10-ed5", StringComparison.Ordinal)).ShouldHaveSingleItem();
        Expect(matrix.GetProperty("Profile"), "ProcessingCombination", "XML10-ed5/NS10-ed3");
        var cases = matrix.GetProperty("Results").EnumerateArray().ToArray(); (cases.Select(r => Get(r, "Id"))).ToArray().ShouldBe((originals.Select(o => o.Id)).ToArray());
        CanonicalHash(JsonSerializer.SerializeToElement(cases.Select(r => new { Id = Get(r, "Id"), CoverageStatus = Get(r, "CoverageStatus"), CoverageReason = Get(r, "CoverageReason") }))).ShouldBe("daa7603b8532a14b96b5ff9d5f94322772688767e43ec76bcb3477e392529fc1");
        var inventory = originals.Zip(cases).Select(pair =>
        {
            var (original, item) = pair; Expect(item, "Attributes", original.Attributes);
            bool valid = string.Equals(original.Attributes.GetValueOrDefault("TYPE"), "valid", StringComparison.Ordinal), hasOutput = !string.IsNullOrEmpty(original.Attributes.GetValueOrDefault("OUTPUT"));
            string status = Get(item, "CoverageStatus"); (new[] { "applicable", "not-applicable", "optional", "policy-excluded", "unresolved" }).Contains(status, StringComparer.Ordinal).ShouldBeTrue();
            var reasons = new List<string>(); if (!valid) reasons.Add("noneligible-type"); if (!hasOutput) reasons.Add("missing-output");
            if (!string.IsNullOrEmpty(original.Attributes.GetValueOrDefault("OUTPUT3"))) reasons.Add("output3-not-evaluated");
            if (!string.Equals(status, "applicable", StringComparison.Ordinal)) reasons.Add(status + ": " + Get(item, "CoverageReason"));
            return new InventoryRow(original.Id, original.Attributes, original.InputMember, original.ExpectedMember, valid && hasOutput && string.Equals(status, "applicable", StringComparison.Ordinal), reasons.ToArray());
        }).ToArray();
        ValidateSelection(inventory, inventory.Where(r => r.Eligible).Select(r => r.Id).ToArray()); return inventory;
    }

    internal static void ValidateSelection(IEnumerable<InventoryRow> inventory, string[] selected)
    {
        inventory.Count(r => string.Equals(r.Attributes.GetValueOrDefault("TYPE"), "valid", StringComparison.Ordinal) && !string.IsNullOrEmpty(r.Attributes.GetValueOrDefault("OUTPUT"))).ShouldBe(366);
        selected.Length.ShouldBe(227); Hash(Encoding.UTF8.GetBytes(string.Join('\n', selected) + "\n")).ShouldBe(SelectionHash);
    }

    internal static void CheckBatch(JsonElement report, string manifest, JsonElement overlay, InventoryRow[] batch, MatrixArchiveVerification archive, int exit)
    {
        Expect(report, "Profile", Profile); Expect(report, "Manifest", manifest); Equal(overlay, report.GetProperty("AppliedOverlay"));
        Expect(report, "ManifestIdentity", new { Length = 3505, Sha256 = ManifestHash });
        Expect(report, "FileLimit", 4194304); Expect(report, "TotalLimit", ReportLimit);
        var rows = report.GetProperty("Results").EnumerateArray().ToArray(); (rows.Select(r => Get(r, "Id"))).ToArray().ShouldBe((batch.Select(r => r.Id)).ToArray());
        exit.ShouldBe(rows.All(r => string.Equals(Get(r, "Status"), "pass", StringComparison.Ordinal)) ? 0 : 1);
        string root = Path.GetDirectoryName(manifest)!;
        for (int i = 0; i < rows.Length; i++)
        {
            var row = rows[i]; var original = batch[i]; Expect(row, "Attribute", "OUTPUT"); Expect(row, "Attributes", original.Attributes);
            foreach (var (field, member) in new[] { ("Input", original.InputMember), ("Expected", original.ExpectedMember) })
            {
                member.ShouldNotBeNull(); member.ShouldStartWith("xmlconf/",Shouldly.Case.Sensitive);
                var entry = archive.GetFile(member); entry.Length.ShouldBeInRange(0,4194304);
                using var source = entry.Open(); var bytes = new byte[checked((int)entry.Length)]; source.ReadExactly(bytes); source.ReadByte().ShouldBe(-1);
                Expect(row, field, new { Length = bytes.Length, Sha256 = Hash(bytes) });
                Expect(row, field + "Path", Path.Combine(root, member["xmlconf/".Length..]));
            }
            CheckComparison(row);
        }
    }

    internal static void CheckComparison(JsonElement row)
    {
        var expected = row.GetProperty("Expected"); var actual = row.GetProperty("Actual"); var difference = row.GetProperty("FirstDifferingByte");
        string status = Get(row, "Status");
        (new[] { "pass", "mismatch", "unsupported", "resource-limit", "parse-error", "invalid-input", "invalid-selection" }).Contains(status, StringComparer.Ordinal).ShouldBeTrue();
        if (string.Equals(status, "pass", StringComparison.Ordinal)) { actual.ValueKind.ShouldNotBe(JsonValueKind.Null); Equal(expected, actual); difference.ValueKind.ShouldBe(JsonValueKind.Null); }
        else if (string.Equals(status, "mismatch", StringComparison.Ordinal))
        {
            Fields(actual, "Length", "Sha256"); Equivalent(actual, expected).ShouldBeFalse(); int actualLength = actual.GetProperty("Length").GetInt32(); (actualLength >= 0).ShouldBeTrue();
            Get(actual, "Sha256").ShouldMatch("^[0-9a-f]{64}$"); int expectedLength = expected.GetProperty("Length").GetInt32(), offset = difference.GetInt32();
            int common = Math.Min(actualLength, expectedLength); offset.ShouldBeInRange(0,common); (offset < common || actualLength != expectedLength).ShouldBeTrue();
        }
        else { actual.ValueKind.ShouldBe(JsonValueKind.Null); difference.ValueKind.ShouldBe(JsonValueKind.Null); }
    }

    internal static void WriteSummary(string path, InventoryRow[] inventory)
    {
        var counts = inventory.GroupBy(r => r.Status, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.Count(), StringComparer.Ordinal);
        int Sum(params string[] keys) => keys.Sum(k => counts.GetValueOrDefault(k));
        using var file = new FileStream(path, FileMode.CreateNew);
        JsonSerializer.Serialize(file, new { ArchiveSha256 = ArchiveHash, Targets = inventory.Count(r => r.Eligible), Counts = counts,
            Scope = "Original Second Form OUTPUT only; unsupported/errors/mismatches are not passes; no certification.", Errors = Sum("parse-error", "invalid-input", "invalid-selection"),
            Mismatches = Sum("mismatch"), NonEvaluated = Sum("not-evaluated", "unsupported", "resource-limit"), Inventory = inventory });
    }
}
